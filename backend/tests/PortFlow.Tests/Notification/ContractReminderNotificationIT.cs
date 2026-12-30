using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using PortFlow.Notification.Events;
using PortFlow.Host.F11;
using PortFlow.Notification;
using PortFlow.Notification.Application;
using PortFlow.Notification.Realtime;
using PortFlow.Shared;
using PortFlow.Shared.Events;
using PortFlow.Shared.Outbox;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Scheduling;
using PortFlow.Shared.Security;
using PortFlow.Tests.Support;
using PortFlow.Tests.Support.Security;

namespace PortFlow.Tests.Notification;

public sealed class ContractReminderNotificationIT(IntegrationFixture fixture) : IntegrationTest(fixture)
{
    [Fact]
    public async Task RecoversCommittedReminderAndDeliversOnlyToOwnerWithoutDuplicatingReadNotification()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        using var socket = await ConnectAsync(SeedUser.SALESMGR, token);
        using var otherSocket = await ConnectAsync(SeedUser.LEGAL01, token);
        var owner = SeedUser.SALESMGR.Id;
        var reminder = new ContractExpiringSoon(
            new EventMetadata(Guid.NewGuid(), SystemClock.Instance.GetCurrentInstant(),
                SystemUser.Instance.Id, SystemUser.Instance.FullName, "contract-reminder-test"),
            Guid.NewGuid(), "HD-TEST-001", new LocalDate(2081, 2, 5), 15, owner);
        var sourceId = reminder.Metadata.EventId;
        var live = Fixture.App.Services;

        // Commit with the normal worker registrations but without starting its background dispatcher.
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Portflow:Datasource:Url"] = Fixture.Postgres.GetConnectionString()
        });
        builder.AddPortFlowShared();
        builder.Services.AddPortFlowNotifications(serveApi: false);
        await using (var worker = builder.Services.BuildServiceProvider())
        {
            AssertComposition(worker);
            await PublishAsync(worker, reminder, token);
        }

        AssertComposition(live, expectJob: true);
        Assert.Equal(1, await SourcePublicationsAsync(sourceId, completed: false));
        Assert.Equal(0, await CountAsync("""
            SELECT count(*) FROM shared.event_publication
            WHERE (serialized_event::jsonb->'metadata'->>'eventId')::uuid=@sourceId
              AND jsonb_exists(serialized_event::jsonb, 'daysLeft')
            """, new { sourceId }));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM notification.notification WHERE source_event_id=@sourceId",
            new { sourceId }));

        await live.GetRequiredService<IncompleteEventPublications>().ResubmitOlderThanAsync(TimeSpan.Zero, token);
        await Eventually.UntilAsync(async () => await SourcePublicationsAsync(sourceId, completed: true) == 1,
            TimeSpan.FromSeconds(10));
        var notificationId = await ScalarAsync<Guid>(
            "SELECT id FROM notification.notification WHERE source_event_id=@sourceId", new { sourceId });
        Assert.Equal(notificationId, await ReceiveNotificationAsync(socket, notificationId, token));
        Assert.Equal(1, await CountAsync("""
            SELECT count(*) FROM notification.notification
            WHERE id=@notificationId AND source_event_id=@sourceId AND recipient_user_id=@owner
              AND type='contract.ExpiringSoon' AND title=@title AND body=@body AND link=@link
            """, new
        {
            notificationId, sourceId, owner,
            title = "Hợp đồng sắp hết hạn",
            body = "Hợp đồng HD-TEST-001 sẽ hết hạn sau 15 ngày (ngày 05/02/2081).",
            link = $"/contracts/{reminder.ContractId:D}"
        }));

        using var ownerClient = ClientAs(SeedUser.SALESMGR);
        using var otherClient = ClientAs(SeedUser.LEGAL01);
        Assert.Contains(notificationId.ToString("D"), await ownerClient.GetStringAsync("/api/v1/notifications?size=100", token));
        Assert.DoesNotContain(notificationId.ToString("D"), await otherClient.GetStringAsync("/api/v1/notifications?size=100", token));
        using var forbiddenRead = await otherClient.PutAsync($"/api/v1/notifications/{notificationId:D}/read", null, token);
        Assert.Equal(HttpStatusCode.NotFound, forbiddenRead.StatusCode);
        using var markRead = await ownerClient.PutAsync($"/api/v1/notifications/{notificationId:D}/read", null, token);
        Assert.Equal(HttpStatusCode.NoContent, markRead.StatusCode);
        var readAt = await ScalarAsync<string>("SELECT read_at::text FROM notification.notification WHERE id=@notificationId",
            new { notificationId });
        Assert.False(string.IsNullOrWhiteSpace(readAt));

        await PublishAsync(live, reminder, token);
        await Eventually.UntilAsync(async () => await SourcePublicationsAsync(sourceId, completed: true) == 2, TimeSpan.FromSeconds(10));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM notification.notification WHERE source_event_id=@sourceId",
            new { sourceId }));
        Assert.Equal(readAt, await ScalarAsync<string>("SELECT read_at::text FROM notification.notification WHERE id=@notificationId",
            new { notificationId }));
        Assert.Equal(1, await CountAsync("""
            SELECT count(*) FROM shared.event_publication
            WHERE event_type LIKE '%.NotificationCreated,%' AND (serialized_event::jsonb->>'notificationId')::uuid=@notificationId
            """, new { notificationId }));

        using var noSignal = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ReceiveNotificationAsync(otherSocket, notificationId, noSignal.Token));
    }

    private static void AssertComposition(IServiceProvider services, bool expectJob = false)
    {
        var listener = Assert.Single(services.GetServices<DomainEventListenerRegistration>(),
            registration => registration.EventType == typeof(ContractExpiringSoon));
        Assert.Equal(typeof(ContractExpiringSoonNotificationHandler), listener.HandlerType);
        if (expectJob)
            Assert.Single(services.GetServices<ScheduledJobRegistration>(),
                registration => registration.JobType == typeof(ContractReminderJob));
        else
            Assert.DoesNotContain(services.GetServices<ScheduledJobRegistration>(),
                registration => registration.JobType == typeof(ContractReminderJob));
    }

    private static async Task PublishAsync(IServiceProvider host, ContractExpiringSoon reminder, CancellationToken ct)
    {
        await using var scope = host.CreateAsyncScope();
        var services = scope.ServiceProvider;
        await services.GetRequiredService<ITransactionRunner>().ExecuteAsync(
            token => services.GetRequiredService<DomainEventPublisher>().PublishAsync(reminder, token), ct);
    }

    private Task<long> SourcePublicationsAsync(Guid sourceId, bool completed) =>
        CountAsync("""
            SELECT count(*) FROM shared.event_publication
            WHERE listener_id=@listener AND (serialized_event::jsonb->'metadata'->>'eventId')::uuid=@sourceId
              AND (completion_date IS NOT NULL)=@completed
            """, new { sourceId, completed, listener = typeof(ContractExpiringSoonNotificationHandler).FullName });

    private async Task<WebSocket> ConnectAsync(SeedUser user, CancellationToken ct)
    {
        var client = Fixture.App.Server.CreateWebSocketClient();
        client.ConfigureRequest = request => request.Headers["Authorization"] = TestJwtIssuer.Bearer(user);
        var socket = await client.ConnectAsync(new Uri("ws://localhost" + NotificationHub.Path), ct);
        await socket.SendAsync(Encoding.UTF8.GetBytes("{\"protocol\":\"json\",\"version\":1}\u001e"),
            WebSocketMessageType.Text, true, ct);
        var buffer = new byte[4096];
        await socket.ReceiveAsync(buffer, ct);
        return socket;
    }

    private static async Task<Guid> ReceiveNotificationAsync(WebSocket socket, Guid expectedId, CancellationToken ct)
    {
        var buffer = new byte[4096];
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer, ct);
            Assert.Equal(WebSocketMessageType.Text, result.MessageType);
            foreach (var payload in Encoding.UTF8.GetString(buffer, 0, result.Count).Split('\u001e', StringSplitOptions.RemoveEmptyEntries))
            {
                using var message = JsonDocument.Parse(payload);
                if (message.RootElement.TryGetProperty("target", out var target) && target.GetString() == "NotificationCreated")
                {
                    var id = message.RootElement.GetProperty("arguments")[0].GetProperty("notificationId").GetGuid();
                    if (id == expectedId) return id;
                }
            }
        }
    }
}

