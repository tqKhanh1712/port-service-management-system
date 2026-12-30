using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using Npgsql;
using PortFlow.Notification.Realtime;
using PortFlow.Pricing.Api;
using PortFlow.Pricing.Application;
using PortFlow.Shared.Config;
using PortFlow.Shared.Events;
using PortFlow.Shared.Outbox;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Scheduling;
using PortFlow.Shared.Time;
using PortFlow.Tests.Support;
using PortFlow.Tests.Support.Security;

namespace PortFlow.Tests.Pricing;

public sealed class PricingLifecycleIT(IntegrationFixture fixture) : IntegrationTest(fixture)
{
    [Fact]
    public async Task NFR01_DatabaseConstraints_RejectInvalidScopeRangeOverlapAndNoticeThreshold()
    {
        var ownerId = SeedUser.ADMIN.Id;
        var customerId = Guid.NewGuid();
        var today = await TodayAsync();

        var invalidScope = await Assert.ThrowsAsync<PostgresException>(() => InsertPriceListAsync(
            Guid.NewGuid(), "CONTRACT", null, "HANDLING", "DRAFT", today, today.PlusDays(30), ownerId));
        Assert.Equal("23514", invalidScope.SqlState);

        var invalidRange = await Assert.ThrowsAsync<PostgresException>(() => InsertPriceListAsync(
            Guid.NewGuid(), "CUSTOMER", customerId, "HANDLING", "DRAFT", today.PlusDays(10), today, ownerId));
        Assert.Equal("23514", invalidRange.SqlState);

        var firstId = Guid.NewGuid();
        await InsertPriceListAsync(
            firstId, "CUSTOMER", customerId, "HANDLING", "EFFECTIVE", today, today.PlusDays(30), ownerId);

        var overlap = await Assert.ThrowsAsync<PostgresException>(() => InsertPriceListAsync(
            Guid.NewGuid(), "CUSTOMER", customerId, "HANDLING", "EFFECTIVE", today.PlusDays(5), today.PlusDays(20), ownerId, listVersion: 2));
        Assert.Equal("23P01", overlap.SqlState);

        var invalidThreshold = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync("""
            INSERT INTO pricing.expiry_notice (price_list_id, valid_to, days_before, event_id)
            VALUES (@id, @validTo, 10, @eventId)
            """, new { id = firstId, validTo = today.PlusDays(30).ToDateOnly(), eventId = Guid.NewGuid() }));
        Assert.Equal("23514", invalidThreshold.SqlState);
    }

    [Fact]
    public async Task NFR02_ConcurrentExpiryAttemptsEmitOneEventOfEachTypeWithSameSourceId()
    {
        var today = await TodayAsync();
        var id = Guid.NewGuid();
        await InsertPriceListAsync(
            id, "CUSTOMER", Guid.NewGuid(), "HANDLING", "EFFECTIVE", today.PlusDays(-10), today.PlusDays(15), SeedUser.ADMIN.Id);

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            await using var scope = Fixture.App.Services.CreateAsyncScope();
            var api = scope.ServiceProvider.GetRequiredService<IPriceListLifecycleApi>();
            return await api.PublishExpiringSoonAsync(id);
        }));

        Assert.Equal(1, results.Count(r => r));
        var eventId = await MarkerIdAsync(id);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM pricing.expiry_notice WHERE price_list_id=@id", new { id }));
        Assert.Equal(2, await PublicationCountAsync<PriceListExpiringSoon>(eventId));
        Assert.Equal(1, await PublicationCountAsync<PriceListExpiryNotificationRequested>(eventId));
        Assert.Equal(3, await CountAsync("""
            SELECT count(DISTINCT id) FROM shared.event_publication
            WHERE (serialized_event::jsonb->'metadata'->>'eventId')=@source
            """, new { source = eventId.ToString("D") }));
    }

    [Fact]
    public async Task NFR06_GetExpiringPriceLists_PaginatesDeterministicallyWithCursor()
    {
        var today = await TodayAsync();
        var ownerId = SeedUser.ADMIN.Id;

        var id1 = Guid.NewGuid();
        var id2 = Guid.NewGuid();
        var id3 = Guid.NewGuid();
        var draftId = Guid.NewGuid();
        var farId = Guid.NewGuid();

        await InsertPriceListAsync(id1, "CUSTOMER", Guid.NewGuid(), "HANDLING", "EFFECTIVE", today.PlusDays(-5), today.PlusDays(5), ownerId);
        await InsertPriceListAsync(id2, "CUSTOMER", Guid.NewGuid(), "HANDLING", "EFFECTIVE", today.PlusDays(-5), today.PlusDays(10), ownerId);
        await InsertPriceListAsync(id3, "CUSTOMER", Guid.NewGuid(), "HANDLING", "EFFECTIVE", today.PlusDays(-5), today.PlusDays(20), ownerId);
        await InsertPriceListAsync(draftId, "CUSTOMER", Guid.NewGuid(), "HANDLING", "DRAFT", today.PlusDays(-5), today.PlusDays(10), ownerId);
        await InsertPriceListAsync(farId, "CUSTOMER", Guid.NewGuid(), "HANDLING", "EFFECTIVE", today.PlusDays(-5), today.PlusDays(40), ownerId);

        await using var scope = Fixture.App.Services.CreateAsyncScope();
        var readApi = scope.ServiceProvider.GetRequiredService<IPriceListReadApi>();

        var collected = new List<ExpiringPriceListItem>();
        ExpiringPriceListCursor? cursor = null;
        var pageCount = 0;
        do
        {
            var page = await readApi.GetExpiringPriceListsAsync(today, today.PlusDays(30), cursor, limit: 2);
            collected.AddRange(page.Items.Where(x => x.Id == id1 || x.Id == id2 || x.Id == id3 || x.Id == draftId || x.Id == farId));
            cursor = page.NextCursor;
            pageCount++;
            if (!page.HasMore)
                break;
        }
        while (pageCount < 20);

        Assert.Equal([id1, id2, id3], collected.Select(x => x.Id).ToArray());
        Assert.All(collected, x => Assert.Equal(ownerId, x.OwnerId));
    }

    [Fact]
    public async Task NFR10_ExpiryDateUpdateStartsNewCycle_AndCatchUpSkipsLargerThreshold()
    {
        var today = await TodayAsync();
        var id = Guid.NewGuid();
        await InsertPriceListAsync(
            id, "CUSTOMER", Guid.NewGuid(), "HANDLING", "EFFECTIVE", today.PlusDays(-10), today.PlusDays(28), SeedUser.ADMIN.Id);

        await using var scope = Fixture.App.Services.CreateAsyncScope();
        var api = scope.ServiceProvider.GetRequiredService<IPriceListLifecycleApi>();

        Assert.True(await api.PublishExpiringSoonAsync(id));
        Assert.False(await api.PublishExpiringSoonAsync(id));
        Assert.Equal(30, await ScalarAsync<int>("SELECT days_before FROM pricing.expiry_notice WHERE price_list_id = @id", new { id }));

        await ExecuteAsync(
            "UPDATE pricing.price_list SET valid_to = @newValidTo WHERE id = @id",
            new { id, newValidTo = today.PlusDays(12).ToDateOnly() });

        Assert.True(await api.PublishExpiringSoonAsync(id));
        var thresholds = await ListAsync<int>(
            "SELECT days_before FROM pricing.expiry_notice WHERE price_list_id = @id ORDER BY days_before",
            new { id });
        Assert.Equal([15, 30], thresholds);
    }

    [Fact]
    public async Task ExistingJobDeliversToBellAndLegacyStoreAndRealtimeWithoutChangingReadStateOnReplay()
    {
        var registrations = Fixture.App.Services.GetServices<ScheduledJobRegistration>();
        Assert.Single(registrations, registration => registration.JobType == typeof(PriceListExpiryReminderJob));
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        var job = scope.ServiceProvider.GetRequiredService<PriceListExpiryReminderJob>();
        Assert.Equal("Asia/Ho_Chi_Minh", job.Schedule.TimeZone?.Id);
        Assert.Equal(TimeSpan.FromMinutes(1),
            job.Schedule.DelayFrom(new DateTimeOffset(2026, 11, 28, 0, 59, 0, TimeSpan.Zero)));

        var today = await TodayAsync();
        var id = Guid.NewGuid();
        var expiry = today.PlusDays(12);
        var manager = SeedUser.SALESMGR.Id;
        var otherManager = await SeedManagerAsync(SeedUser.DEPT_KD, true);
        await SeedManagerAsync(SeedUser.DEPT_KD, false);
        await SeedManagerAsync(SeedUser.DEPT_PC, true);
        Guid[] expected = [manager, otherManager];
        await InsertPriceListAsync(id, "CUSTOMER", Guid.NewGuid(), "HANDLING", "EFFECTIVE",
            today.PlusDays(-10), expiry, manager, department: SeedUser.DEPT_KD);
        var code = await ScalarAsync<string>("SELECT code FROM pricing.price_list WHERE id=@id", new { id });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        using var socket = await ConnectAsync(ct);

        await job.RunAsync(ct);
        var eventId = await MarkerIdAsync(id);
        var request = JsonSerializer.Deserialize<PriceListExpiryNotificationRequested>(
            await ScalarAsync<string>("""
                SELECT serialized_event FROM shared.event_publication
                WHERE event_type LIKE '%.PriceListExpiryNotificationRequested,%'
                  AND (serialized_event::jsonb->'metadata'->>'eventId')=@source
                """, new { source = eventId.ToString("D") }), JsonConfig.Options)!;
        Assert.Equal(expected.Order(), request.RecipientUserIds.Order());
        Assert.Equal(15, request.ReminderThreshold);
        Assert.Equal(12, request.DaysLeft);
        Assert.Equal(expiry, request.ValidTo);

        await Eventually.UntilAsync(async () =>
            await CountAsync("SELECT count(*) FROM notification.notification WHERE source_event_id=@eventId", new { eventId }) == 2 &&
            await CountAsync("SELECT count(*) FROM pricing.notification WHERE event_id=@eventId", new { eventId }) == 2,
            TimeSpan.FromSeconds(10));
        Assert.Equal(expected.Order(), (await ListAsync<Guid>(
            "SELECT user_id FROM pricing.notification WHERE event_id=@eventId", new { eventId })).Order());
        Assert.Equal(expected.Order(), (await ListAsync<Guid>(
            "SELECT recipient_user_id FROM notification.notification WHERE source_event_id=@eventId", new { eventId })).Order());
        var notificationId = await ScalarAsync<Guid>("""
            SELECT id FROM notification.notification WHERE source_event_id=@eventId AND recipient_user_id=@manager
              AND type='pricing.ExpiringSoon' AND title='Bảng giá sắp hết hạn' AND body=@body AND link=@link
            """, new
        {
            eventId, manager,
            body = $"Bảng giá {code} sẽ hết hạn sau 12 ngày (ngày {expiry.ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture)}).",
            link = $"/pricing/{id:D}"
        });
        Assert.NotEqual(Guid.Empty, notificationId);
        await ExpectSignalAsync(socket, notificationId, ct);

        using var owner = ClientAs(SeedUser.SALESMGR);
        using var outsider = ClientAs(SeedUser.LEGAL01);
        Assert.Contains(notificationId.ToString("D"), await owner.GetStringAsync("/api/v1/notifications?size=100", ct));
        Assert.DoesNotContain(notificationId.ToString("D"), await outsider.GetStringAsync("/api/v1/notifications?size=100", ct));
        using var denied = await outsider.PutAsync($"/api/v1/notifications/{notificationId}/read", null, ct);
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        var before = await UnreadAsync(owner, ct);
        using var marked = await owner.PutAsync($"/api/v1/notifications/{notificationId}/read", null, ct);
        Assert.Equal(HttpStatusCode.NoContent, marked.StatusCode);
        Assert.Equal(before - 1, await UnreadAsync(owner, ct));
        var readAt = await ScalarAsync<string>("SELECT read_at::text FROM notification.notification WHERE id=@notificationId",
            new { notificationId });
        Assert.False(string.IsNullOrWhiteSpace(readAt));

        // Replay an immutable recipient snapshot even after a manager changes department membership.
        await ExecuteAsync("UPDATE identity.app_user SET active=false WHERE id=@otherManager", new { otherManager });
        var services = scope.ServiceProvider;
        await services.GetRequiredService<ITransactionRunner>().ExecuteAsync(
            token => services.GetRequiredService<DomainEventPublisher>().PublishAsync(request, token), ct);
        await Eventually.UntilAsync(async () =>
            await PublicationCountAsync<PriceListExpiryNotificationRequested>(eventId, completedOnly: true) == 2,
            TimeSpan.FromSeconds(10));
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM notification.notification WHERE source_event_id=@eventId", new { eventId }));
        Assert.Equal(readAt, await ScalarAsync<string>("SELECT read_at::text FROM notification.notification WHERE id=@notificationId",
            new { notificationId }));
        Assert.Equal(1, await CountAsync("""
            SELECT count(*) FROM shared.event_publication
            WHERE event_type LIKE '%.NotificationCreated,%' AND serialized_event::jsonb->>'notificationId'=@notification
            """, new { notification = notificationId.ToString("D") }));
    }

    [Fact]
    public async Task MarkerAndBothEventTypesRollBackTogetherAndRetrySucceeds()
    {
        var day = await TodayAsync();
        var id = Guid.NewGuid();
        await InsertPriceListAsync(id, "CUSTOMER", Guid.NewGuid(), "HANDLING", "EFFECTIVE",
            day.PlusDays(-10), day.PlusDays(7), SeedUser.ADMIN.Id);
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var api = services.GetRequiredService<IPriceListLifecycleApi>();
        var session = services.GetRequiredService<DbSession>();
        var failure = new InvalidOperationException("Force rollback");

        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() =>
            services.GetRequiredService<ITransactionRunner>().ExecuteAsync(async ct =>
            {
                Assert.True(await api.PublishExpiringSoonAsync(id, ct));
                var conn = await session.OpenAsync(ct);
                var counts = await conn.QuerySingleAsync<(int Markers, int Publications)>("""
                    SELECT (SELECT count(*)::int FROM pricing.expiry_notice WHERE price_list_id=@id),
                           (SELECT count(*)::int FROM shared.event_publication WHERE serialized_event::jsonb->>'priceListId'=@listId)
                    """, new { id, listId = id.ToString("D") }, session.Transaction);
                Assert.Equal((1, 3), counts);
                throw failure;
            })));

        Assert.Equal(0, await CountAsync("SELECT count(*) FROM pricing.expiry_notice WHERE price_list_id=@id", new { id }));
        Assert.Equal(0, await CountAsync("""
            SELECT count(*) FROM shared.event_publication WHERE serialized_event::jsonb->>'priceListId'=@listId
            """, new { listId = id.ToString("D") }));
        Assert.True(await api.PublishExpiringSoonAsync(id));
        var sourceId = await MarkerIdAsync(id);
        Assert.Equal(2, await PublicationCountAsync<PriceListExpiringSoon>(sourceId));
        Assert.Equal(1, await PublicationCountAsync<PriceListExpiryNotificationRequested>(sourceId));
    }

    [Fact]
    public async Task MissingF09ListenerRollsBackMarkerWithoutPublishing()
    {
        var today = await TodayAsync();
        var id = Guid.NewGuid();
        await InsertPriceListAsync(id, "CUSTOMER", Guid.NewGuid(), "HANDLING", "EFFECTIVE",
            today.PlusDays(-10), today.PlusDays(7), SeedUser.ADMIN.Id);
        await using var app = Fixture.App.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.Remove(services.Single(descriptor => descriptor.ImplementationInstance
                is DomainEventListenerRegistration registration &&
                registration.EventType == typeof(PriceListExpiryNotificationRequested)));
        }));
        await using var scope = app.Services.CreateAsyncScope();
        var api = scope.ServiceProvider.GetRequiredService<IPriceListLifecycleApi>();

        await Assert.ThrowsAsync<InvalidOperationException>(() => api.PublishExpiringSoonAsync(id));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM pricing.expiry_notice WHERE price_list_id=@id", new { id }));
        Assert.Equal(0, await CountAsync("""
            SELECT count(*) FROM shared.event_publication WHERE serialized_event::jsonb->>'priceListId'=@listId
            """, new { listId = id.ToString("D") }));
    }

    [Fact]
    public async Task PendingLegacyPublicationRecoversWithoutBackfillingBellOrChangingReadState()
    {
        var today = await TodayAsync();
        var id = Guid.NewGuid();
        var owner = SeedUser.ADMIN.Id;
        await InsertPriceListAsync(id, "CUSTOMER", Guid.NewGuid(), "HANDLING", "EFFECTIVE",
            today.PlusDays(-10), today.PlusDays(7), owner);
        var source = Guid.NewGuid();
        var legacy = new PriceListExpiringSoon(
            new EventMetadata(source, SystemClock.Instance.GetCurrentInstant(), owner, "test", "legacy-expiry"),
            id, "LEGACY", null, today.PlusDays(7), 7, owner);
        var payload = JsonSerializer.Serialize(legacy, JsonConfig.Options);
        var listener = typeof(PricingNotifications).FullName;
        await ExecuteAsync("""
            INSERT INTO pricing.notification(id,event_id,user_id,kind,title,body,href,read_at)
            VALUES(gen_random_uuid(),@source,@owner,'PriceListExpiringSoon','old','old',@link,'2080-01-01T00:00:00Z');
            INSERT INTO shared.event_publication(id,listener_id,event_type,serialized_event,publication_date,status,completion_attempts)
            VALUES(gen_random_uuid(),@listener,@type,@payload,now()-interval '1 minute','PUBLISHED',0)
            """, new { source, owner, listener, type = EventTargets.TypeName(typeof(PriceListExpiringSoon)), payload, link = $"/pricing/{id:D}" });
        var before = await ScalarAsync<string>("SELECT read_at::text FROM pricing.notification WHERE event_id=@source", new { source });

        await Fixture.App.Services.GetRequiredService<IncompleteEventPublications>()
            .ResubmitOlderThanAsync(TimeSpan.FromSeconds(30), default);
        Assert.Equal(1, await PublicationCountAsync<PriceListExpiringSoon>(source, completedOnly: true));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM pricing.notification WHERE event_id=@source", new { source }));
        Assert.Equal(before, await ScalarAsync<string>("SELECT read_at::text FROM pricing.notification WHERE event_id=@source", new { source }));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM notification.notification WHERE source_event_id=@source", new { source }));
        Assert.Equal(0, await PublicationCountAsync<PriceListExpiryNotificationRequested>(source));
    }

    private Task<Guid> MarkerIdAsync(Guid id) =>
        ScalarAsync<Guid>("SELECT event_id FROM pricing.expiry_notice WHERE price_list_id=@id", new { id });

    private Task<long> PublicationCountAsync<T>(Guid source, bool completedOnly = false) =>
        CountAsync("""
            SELECT count(*) FROM shared.event_publication
            WHERE event_type=@type AND (serialized_event::jsonb->'metadata'->>'eventId')=@source
              AND (NOT @completedOnly OR completion_date IS NOT NULL)
            """, new { type = EventTargets.TypeName(typeof(T)), source = source.ToString("D"), completedOnly });

    private async Task<Guid> SeedManagerAsync(Guid department, bool active)
    {
        var id = Guid.NewGuid();
        await ExecuteAsync("""
            INSERT INTO identity.app_user(id,username,full_name,department_id,active)
            VALUES(@id,@username,'Pricing expiry test manager',@department,@active);
            INSERT INTO identity.user_role(user_id,role_code) VALUES(@id,'SALES_MANAGER')
            """, new { id, username = $"pricing-expiry-{id:N}", department, active });
        return id;
    }

    private static async Task<int> UnreadAsync(HttpClient client, CancellationToken ct)
    {
        using var payload = JsonDocument.Parse(await client.GetStringAsync("/api/v1/notifications/unread-count", ct));
        return payload.RootElement.GetProperty("count").GetInt32();
    }

    private async Task<WebSocket> ConnectAsync(CancellationToken ct)
    {
        var client = Fixture.App.Server.CreateWebSocketClient();
        client.ConfigureRequest = request => request.Headers["Authorization"] = TestJwtIssuer.Bearer(SeedUser.SALESMGR);
        var socket = await client.ConnectAsync(new Uri("ws://localhost" + NotificationHub.Path), ct);
        await socket.SendAsync(Encoding.UTF8.GetBytes("{\"protocol\":\"json\",\"version\":1}\u001e"),
            WebSocketMessageType.Text, true, ct);
        var buffer = new byte[4096];
        await socket.ReceiveAsync(buffer, ct);
        return socket;
    }

    private static async Task ExpectSignalAsync(WebSocket socket, Guid expected, CancellationToken ct)
    {
        var buffer = new byte[8192];
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer, ct);
            Assert.Equal(WebSocketMessageType.Text, result.MessageType);
            foreach (var frame in Encoding.UTF8.GetString(buffer, 0, result.Count).Split('\u001e', StringSplitOptions.RemoveEmptyEntries))
            {
                using var message = JsonDocument.Parse(frame);
                var root = message.RootElement;
                if (root.TryGetProperty("target", out var target) && target.GetString() == "NotificationCreated" &&
                    root.GetProperty("arguments")[0].GetProperty("notificationId").GetGuid() == expected)
                    return;
            }
        }
    }
    private async Task<LocalDate> TodayAsync()
    {
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        return scope.ServiceProvider.GetRequiredService<IBusinessClock>().Today();
    }

    private Task InsertPriceListAsync(
        Guid id,
        string scope,
        Guid? scopeId,
        string serviceType,
        string status,
        LocalDate validFrom,
        LocalDate? validTo,
        Guid ownerId,
        int listVersion = 1, Guid? department = null) =>
        ExecuteAsync("""
            INSERT INTO pricing.price_list (
                id, code, scope, scope_id, service_type, name, list_version,
                status, valid_from, valid_to, created_by, owner_department_id
            )
            VALUES (
                @id, @code, @scope, @scopeId, @serviceType, @name, @listVersion,
                @status, @validFrom, @validTo, @ownerId, @department
            )
            """, new
        {
            id,
            code = $"BG-IT-{id.ToString("N")[..8].ToUpperInvariant()}",
            scope,
            scopeId,
            serviceType,
            name = "IT Price List",
            listVersion,
            status,
            validFrom = validFrom.ToDateOnly(),
            validTo = validTo?.ToDateOnly(),
            ownerId,
            department,
        });
}
