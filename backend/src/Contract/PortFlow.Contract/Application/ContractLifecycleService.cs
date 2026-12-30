using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using NodaTime;

using PortFlow.Contract.Api;
using PortFlow.Contract.Api.Events;
using PortFlow.Contract.Infrastructure;
using PortFlow.Shared.Events;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Time;

namespace PortFlow.Contract.Application;

public sealed class ContractLifecycleService(ContractDbContext db, ContractAccess access, ContractReadRepository reads, AddendumApplier applier, DomainEventPublisher events, EventMetadataFactory metadata, IBusinessClock clock, ITransactionRunner tx, ILogger<ContractLifecycleService> log, ContractTimeline timeline) : IContractLifecycleService
{
    public Task<IReadOnlyList<Guid>> FindDueForActivationAsync(LocalDate today, int limit, CancellationToken ct = default) => reads.DueForActivationAsync(today, limit, ct);
    public Task ActivateAsync(Guid id, LocalDate today, CancellationToken ct = default) => tx.ExecuteAsync(async t =>
    {
        if (!await db.Contracts.AnyAsync(c => c.Id == id, t))
            return;
        var c = await access.ContractForUpdateAsync(null, id, t);
        if (!c.CanActivate(today))
            return;
        c.Activate(today, clock.Now());
        await timeline.ActivateAsync(c, clock.Now(), t);
        await db.SaveChangesAsync(t);
        await events.PublishAsync(new ContractActivated(metadata.Create(), id, c.Number, c.CustomerId, c.EffectiveFrom, "SCHEDULE"), t);
    }, ct);
    public Task<IReadOnlyList<Guid>> FindDueForExpiryAsync(LocalDate today, int limit, CancellationToken ct = default) => reads.DueForExpiryAsync(today, limit, ct);
    public Task ExpireAsync(Guid id, LocalDate today, CancellationToken ct = default) => tx.ExecuteAsync(async t =>
    {
        if (!await db.Contracts.AnyAsync(c => c.Id == id, t))
            return;
        var c = await access.ContractForUpdateAsync(null, id, t);
        if (await db.Addenda.AnyAsync(a => a.ContractId == id && a.Type == Domain.AddendumType.EXTENSION && a.Status == Domain.AddendumStatus.APPROVED && a.EffectiveFrom <= today, t))
            throw new PortFlow.Shared.Domain.DomainException(Domain.ContractErrorCode.CTR_INVALID_STATE, "Apply due extension before expiry");
        if (!c.CanExpire(today))
            return;
        c.Expire(today, clock.Now());
        await db.SaveChangesAsync(t);
        await events.PublishAsync(new ContractExpired(metadata.Create(), id, c.Number, c.EffectiveTo), t);
    }, ct);
    public Task<IReadOnlyList<Guid>> FindDueAddendaAsync(LocalDate today, int limit, CancellationToken ct = default) => reads.DueAddendaAsync(today, limit, ct);
    public Task ApplyAddendumAsync(Guid id, LocalDate today, CancellationToken ct = default) => tx.ExecuteAsync(async t =>
    {
        if (!await db.Addenda.AnyAsync(a => a.Id == id, t)) return;
        var a = await access.AddendumForUpdateAsync(null, id, t);
        if (!a.IsDue(today))
            return;
        var c = await access.ContractForUpdateAsync(null, a.ContractId, t);
        await applier.ApplyAsync(a, c, today, clock.Now(), t);
        log.LogInformation("Applied addendum {Addendum} to contract {Contract}", a.Number, c.Number);
    }, ct);
    public Task<IReadOnlyList<ExpiringContract>> FindExpiringOnAsync(LocalDate target, CancellationToken ct = default) => reads.ExpiringOnAsync(target, clock.Today(), ct);
}