using System.Globalization;
using PortFlow.Notification.Events;
using PortFlow.Notification.Infrastructure;
using PortFlow.Pricing.Api;
using PortFlow.Shared.Events;
using PortFlow.Shared.Id;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Time;
using NotificationEntity = PortFlow.Notification.Domain.Notification;

namespace PortFlow.Notification.Application;

public sealed class PriceListExpiryNotificationHandler(
    NotificationStore store, ITransactionRunner tx, IBusinessClock clock, DomainEventPublisher publisher)
    : IDomainEventListener<PriceListExpiryNotificationRequested>
{
    public Task HandleAsync(PriceListExpiryNotificationRequested reminder, CancellationToken ct)
    {
        if (reminder.PriceListId == Guid.Empty || reminder.Metadata.EventId == Guid.Empty ||
            reminder.RecipientUserIds.Contains(Guid.Empty))
            throw new InvalidOperationException("A price-list reminder requires price list, recipient and source event identities.");

        return tx.ExecuteAsync(async token =>
        {
            var createdAt = clock.Now();
            var expiry = reminder.ValidTo.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
            var body = $"Bảng giá {reminder.Code} sẽ hết hạn sau {reminder.DaysLeft} ngày (ngày {expiry}).";
            var link = $"/pricing/{reminder.PriceListId:D}";
            foreach (var recipient in reminder.RecipientUserIds.Distinct())
            {
                var notification = NotificationEntity.Create(recipient, reminder.Metadata, "pricing.ExpiringSoon",
                    "Bảng giá sắp hết hạn", body, link, createdAt);
                if (await store.InsertAsync(notification, token))
                {
                    var metadata = reminder.Metadata with { EventId = UuidV7.Next(), OccurredAt = createdAt };
                    await publisher.PublishAsync(new NotificationCreated(metadata, notification.Id, recipient), token);
                }
            }
        }, ct);
    }
}
