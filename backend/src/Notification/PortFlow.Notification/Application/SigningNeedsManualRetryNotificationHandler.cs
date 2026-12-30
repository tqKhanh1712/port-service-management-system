using Microsoft.Extensions.Logging;
using PortFlow.ESign.Api;
using PortFlow.Identity.Api;
using PortFlow.Notification.Events;
using PortFlow.Notification.Infrastructure;
using PortFlow.Shared.Events;
using PortFlow.Shared.Id;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Time;
using NotificationEntity = PortFlow.Notification.Domain.Notification;

namespace PortFlow.Notification.Application;

public sealed class SigningNeedsManualRetryNotificationHandler(
    IUserDirectory users, NotificationStore store, ITransactionRunner tx, IBusinessClock clock,
    DomainEventPublisher publisher, ILogger<SigningNeedsManualRetryNotificationHandler> logger)
    : IDomainEventListener<SigningNeedsManualRetry>
{
    public Task HandleAsync(SigningNeedsManualRetry e, CancellationToken ct) =>
        tx.ExecuteAsync(async token =>
        {
            var recipients = (await users.FindActiveByRoleAsync("ADMIN", token)).Select(user => user.Id).ToArray();
            if (recipients.Length == 0)
            {
                logger.LogWarning(
                    "Signing manual-retry alert skipped for event {EventId}. Verify F01 has an active ADMIN recipient.",
                    e.Metadata.EventId);
                return;
            }

            var now = clock.Now();
            foreach (var recipient in recipients)
            {
                var notification = NotificationEntity.Create(recipient, e.Metadata, "esign.ManualRetryRequired",
                    "Yêu cầu xử lý ký điện tử", "Có phiên ký điện tử cần quản trị viên xử lý.",
                    "/admin/signing-sessions", now);
                if (await store.InsertAsync(notification, token))
                {
                    var metadata = e.Metadata with
                    {
                        EventId = UuidV7.Next(), OccurredAt = now, ActorId = Guid.Empty, ActorName = "system"
                    };
                    await publisher.PublishAsync(new NotificationCreated(metadata, notification.Id, recipient), token);
                }
            }
        }, ct);
}
