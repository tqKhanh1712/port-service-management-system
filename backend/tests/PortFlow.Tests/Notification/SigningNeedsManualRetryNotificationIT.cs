using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using PortFlow.ESign.Api;
using PortFlow.Notification.Application;
using PortFlow.Shared.Events;
using PortFlow.Shared.Persistence;
using PortFlow.Tests.Support;
using PortFlow.Tests.Support.Security;

namespace PortFlow.Tests.Notification;

public sealed class SigningNeedsManualRetryNotificationIT(IntegrationFixture fixture) : IntegrationTest(fixture)
{
    private static SigningNeedsManualRetry Event() => new(
        new EventMetadata(Guid.NewGuid(), Instant.FromUtc(2026, 11, 17, 0, 0), Guid.Empty, "test", "test"),
        Guid.NewGuid(), "CONTRACT", Guid.NewGuid(), "private provider error");

    [Fact]
    public async Task SharedDeliveryPersistsSafeContentAndConcurrentReplayPreservesReadState()
    {
        var e = Event();
        var id = e.Metadata.EventId;
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var tx = services.GetRequiredService<ITransactionRunner>();
        var publisher = services.GetRequiredService<DomainEventPublisher>();

        await tx.ExecuteAsync(ct => publisher.PublishAsync(e, ct));
        await Eventually.UntilAsync(async () => await CountAsync("""
            SELECT count(*) FROM shared.event_publication
            WHERE serialized_event LIKE @pattern AND listener_id LIKE '%SigningNeedsManualRetryNotificationHandler'
              AND completion_date IS NOT NULL
            """, new { pattern = $"%{id}%" }) == 1, TimeSpan.FromSeconds(20));

        Assert.Equal(1, await CountAsync("""
            SELECT count(*) FROM notification.notification
            WHERE source_event_id=@id AND recipient_user_id=@admin
              AND type='esign.ManualRetryRequired' AND title='Yêu cầu xử lý ký điện tử'
              AND body='Có phiên ký điện tử cần quản trị viên xử lý.' AND link='/admin/signing-sessions'
            """, new { id, admin = SeedUser.ADMIN.Id }));

        var notificationId = await ScalarAsync<Guid>("""
            SELECT id FROM notification.notification WHERE source_event_id=@id AND recipient_user_id=@admin
            """, new { id, admin = SeedUser.ADMIN.Id });
        var ownerResponse = await Http.GetStringAsync("/api/v1/notifications");
        var otherResponse = await ClientAs(SeedUser.SALES01).GetStringAsync("/api/v1/notifications");
        Assert.Contains(notificationId.ToString(), ownerResponse);
        Assert.DoesNotContain(notificationId.ToString(), otherResponse);
        await ExecuteAsync("UPDATE notification.notification SET read_at='2026-11-17T00:00:00Z' WHERE id=@notificationId",
            new { notificationId });

        // Requeue the completed listener record to simulate a lost completion acknowledgement.
        await ExecuteAsync("""
            UPDATE shared.event_publication SET completion_date=NULL
            WHERE serialized_event LIKE @pattern AND listener_id LIKE '%SigningNeedsManualRetryNotificationHandler'
            """, new { pattern = $"%{id}%" });
        using var resubmit = await Http.SendAsync(Json(HttpMethod.Post, "/api/v1/admin/outbox/resubmit",
            null, Guid.NewGuid().ToString()));
        Assert.Equal(System.Net.HttpStatusCode.Accepted, resubmit.StatusCode);
        await Eventually.UntilAsync(async () => await CountAsync("""
            SELECT count(*) FROM shared.event_publication
            WHERE serialized_event LIKE @pattern AND listener_id LIKE '%SigningNeedsManualRetryNotificationHandler'
              AND completion_date IS NOT NULL
            """, new { pattern = $"%{id}%" }) == 1, TimeSpan.FromSeconds(20));

        var concurrent = Event();
        await Task.WhenAll(DeliverAsync(concurrent), DeliverAsync(concurrent), DeliverAsync(e));
        Assert.Equal(1, await CountAsync("""
            SELECT count(*) FROM notification.notification WHERE id=@notificationId AND read_at='2026-11-17T00:00:00Z'
            """, new { notificationId }));
        Assert.Equal(1, await CountAsync("""
            SELECT count(*) FROM notification.notification WHERE source_event_id=@id AND recipient_user_id=@admin
            """, new { id = concurrent.Metadata.EventId, admin = SeedUser.ADMIN.Id }));
    }

    [Fact]
    public async Task NoEligibleAdministratorsCreatesNoNotification()
    {
        var e = Event();
        var adminRole = await ListAsync<string>(
            "SELECT role_code FROM identity.user_role WHERE user_id=@id AND role_code='ADMIN'", new { id = SeedUser.ADMIN.Id });
        await ExecuteAsync("DELETE FROM identity.user_role WHERE user_id=@id AND role_code='ADMIN'", new { id = SeedUser.ADMIN.Id });
        try
        {
            await DeliverAsync(e);
            Assert.Equal(0, await CountAsync("SELECT count(*) FROM notification.notification WHERE source_event_id=@id",
                new { id = e.Metadata.EventId }));
        }
        finally
        {
            if (adminRole.Count > 0)
                await ExecuteAsync("INSERT INTO identity.user_role(user_id, role_code) VALUES(@id, 'ADMIN') ON CONFLICT DO NOTHING",
                    new { id = SeedUser.ADMIN.Id });
        }
    }

    private async Task DeliverAsync(SigningNeedsManualRetry e)
    {
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<SigningNeedsManualRetryNotificationHandler>().HandleAsync(e, default);
    }
}
