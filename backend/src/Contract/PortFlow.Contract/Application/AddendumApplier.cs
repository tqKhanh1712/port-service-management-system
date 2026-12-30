using Microsoft.EntityFrameworkCore;

using NodaTime;

using PortFlow.Contract.Api.Events;
using PortFlow.Contract.Domain;
using PortFlow.Contract.Infrastructure;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Events;

using ContractEntity = PortFlow.Contract.Domain.Contract;
namespace PortFlow.Contract.Application;

public sealed class AddendumApplier(ContractDbContext db, DomainEventPublisher events, EventMetadataFactory metadata, ContractTimeline timeline)
{
    public async Task ApplyAsync(Addendum a, ContractEntity c, LocalDate today, Instant now, CancellationToken ct)
    {
        if (a.Status == AddendumStatus.APPLIED) return;
        if (!a.IsDue(today) || c.Status is not (ContractStatus.APPROVED or ContractStatus.ACTIVE or ContractStatus.EXPIRED))
            throw new DomainException(AddendumErrorCode.ADD_INVALID_STATE, "Addendum/parent is not eligible for application");
        if (await db.Addenda.AnyAsync(x => x.ContractId == c.Id && x.Id != a.Id && x.Status == AddendumStatus.APPROVED && x.EffectiveFrom < a.EffectiveFrom, ct))
            throw new DomainException(AddendumErrorCode.ADD_INVALID_STATE, "Apply earlier approved addenda first");
        var original = await db.ApprovedDocuments.AsNoTracking().SingleOrDefaultAsync(d => d.DocumentType == "ADDENDUM" && d.DocumentId == a.Id && d.Revision == a.Revision, ct)
            ?? throw new DomainException(AddendumErrorCode.ADD_INVALID_STATE, "Approved original is missing; verified legacy reconciliation is required");
        original.Read();
        ContractSubmissionPolicy.Read(a.SubmitConfigSnapshot);
        IReadOnlyList<PriceChangeLine> prices = [];
        LocalDate? end = null;
        switch (a.Changes)
        {
            case Extension e:
                end = e.NewEffectiveTo!.Value;
                var oldEnd = c.EffectiveTo;
                var reactivated = c.ApplyExtension(end.Value, today, now);
                await timeline.CheckpointAsync(c, a, now, ct);
                await timeline.ExtendAsync(c, a, oldEnd, now, ct);
                if (reactivated)
                    await events.PublishAsync(new ContractActivated(metadata.Create(), c.Id, c.Number, c.CustomerId, c.EffectiveFrom, "EXTENSION"), ct);
                break;
            case PaymentTermsChange p:
                await timeline.CheckpointAsync(c, a, now, ct);
                c.ApplyPaymentTerms(p.ToTerms(), now);
                break;
            case ServiceAddition s:
                c.AddServices(s.Services!, a.EffectiveFrom, a.Id, now);
                break;
            case PriceChange p:
                if (p.Lines!.Any(x => !c.Services.Any(s => s.ServiceCode == x.ServiceCode && s.AppliesOn(a.EffectiveFrom))))
                    throw new DomainException(AddendumErrorCode.ADD_INVALID_STATE, "Apply the required service addition first");
                prices = p.Lines!.Select(l => new PriceChangeLine(l.ServiceCode, l.UnitPrice!.Value, l.Currency)).ToList();
                break;
        }
        a.MarkApplied(now);
        await db.SaveChangesAsync(ct);
        await events.PublishAsync(new AddendumEffective(metadata.Create(), a.Id, c.Id, a.Number, a.Type.ToString(), a.EffectiveFrom, prices, end), ct);
    }
}