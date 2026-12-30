using System.Globalization;
using PortFlow.Notification.Events;
using PortFlow.Notification.Infrastructure;
using PortFlow.Shared.Events;
using PortFlow.Shared.Id;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Time;
using NotificationEntity = PortFlow.Notification.Domain.Notification;

namespace PortFlow.Notification.Application;

public sealed class ContractExpiringSoonNotificationHandler(
    NotificationStore store, ITransactionRunner tx, IBusinessClock clock, DomainEventPublisher publisher)
    : IDomainEventListener<ContractExpiringSoon>
{
    public Task HandleAsync(ContractExpiringSoon reminder, CancellationToken ct)
    {
        if (reminder.OwnerId == Guid.Empty || reminder.ContractId == Guid.Empty || reminder.Metadata.EventId == Guid.Empty)
            throw new InvalidOperationException("A contract reminder requires an owner, contract and source event identity.");

        return tx.ExecuteAsync(async token =>
        {
            var createdAt = clock.Now();
            var expiry = reminder.EffectiveTo.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
            var notification = NotificationEntity.Create(reminder.OwnerId, reminder.Metadata, "contract.ExpiringSoon",
                "Hợp đồng sắp hết hạn",
                $"Hợp đồng {reminder.ContractNumber} sẽ hết hạn sau {reminder.DaysLeft ?? reminder.ReminderThreshold} ngày (ngày {expiry}).",
                $"/contracts/{reminder.ContractId:D}", createdAt);

            if (await store.InsertAsync(notification, token))
            {
                var metadata = reminder.Metadata with { EventId = UuidV7.Next(), OccurredAt = createdAt };
                await publisher.PublishAsync(new NotificationCreated(metadata, notification.Id, reminder.OwnerId), token);
            }
        }, ct);
    }
}
