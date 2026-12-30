using PortFlow.Contract.Api;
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

internal sealed class ContractSigningNotificationHandler<TEvent>(
    IContractQuery contracts, IUserDirectory users, NotificationStore store,
    ITransactionRunner tx, IBusinessClock clock, DomainEventPublisher publisher)
    : IDomainEventListener<TEvent> where TEvent : IDomainEvent
{
    public Task HandleAsync(TEvent e, CancellationToken ct) => e switch
    {
        SigningCompleted { DocumentType: "CONTRACT" } done => DeliverAsync(done, done.DocumentId, true, ct),
        SigningFailed { DocumentType: "CONTRACT" } failed => DeliverAsync(failed, failed.DocumentId, false, ct),
        SigningCompleted { DocumentType: "ADDENDUM" } done => DeliverAddendumAsync(done, done.DocumentId, true, ct),
        SigningFailed { DocumentType: "ADDENDUM" } failed => DeliverAddendumAsync(failed, failed.DocumentId, false, ct),
        _ => Task.CompletedTask
    };

    private Task DeliverAsync(IDomainEvent source, Guid id, bool signed, CancellationToken ct) =>
        tx.ExecuteAsync(async token =>
        {
            var recipient = await contracts.GetNotificationOwnerAsync(id, token);
            if (recipient is not { } owner || !await users.IsActiveAsync(owner, token)) return;
            var contract = await contracts.GetSummaryAsync(id, token);
            if (contract is null) return;

            var title = signed ? "Hợp đồng đã ký điện tử" : "Ký điện tử hợp đồng chưa hoàn tất";
            var body = signed
                ? $"Hợp đồng {contract.Number} đã ký thành công."
                : $"Vui lòng kiểm tra phiên ký của hợp đồng {contract.Number}.";
            var type = signed ? nameof(SigningCompleted) : nameof(SigningFailed);
            var now = clock.Now();
            var item = NotificationEntity.Create(owner, source.Metadata, type, title, body, $"/contracts/{id:D}", now);
            if (await store.InsertAsync(item, token))
            {
                var metadata = source.Metadata with { EventId = UuidV7.Next(), OccurredAt = now };
                await publisher.PublishAsync(new NotificationCreated(metadata, item.Id, owner), token);
            }
        }, ct);

    private Task DeliverAddendumAsync(IDomainEvent source, Guid id, bool signed, CancellationToken ct) =>
        tx.ExecuteAsync(async token =>
        {
            var (recipient, number) = await contracts.GetAddendumNotificationInfoAsync(id, token);
            if (recipient is not { } owner || string.IsNullOrWhiteSpace(number) || !await users.IsActiveAsync(owner, token)) return;

            var title = signed ? "Phụ lục đã ký điện tử" : "Ký điện tử phụ lục chưa hoàn tất";
            var body = signed
                ? $"Phụ lục {number} đã ký thành công."
                : $"Vui lòng kiểm tra phiên ký của phụ lục {number}.";
            var type = signed ? nameof(SigningCompleted) : nameof(SigningFailed);
            var now = clock.Now();
            var item = NotificationEntity.Create(owner, source.Metadata, type, title, body, $"/addenda/{id:D}", now);
            if (await store.InsertAsync(item, token))
            {
                var metadata = source.Metadata with { EventId = UuidV7.Next(), OccurredAt = now };
                await publisher.PublishAsync(new NotificationCreated(metadata, item.Id, owner), token);
            }
        }, ct);
}
