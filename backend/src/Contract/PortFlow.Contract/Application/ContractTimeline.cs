using System.Text.Json;

using Microsoft.EntityFrameworkCore;

using NodaTime;

using PortFlow.Contract.Domain;
using PortFlow.Contract.Infrastructure;
using PortFlow.Shared.Config;
using PortFlow.Shared.Domain;

using ContractEntity = PortFlow.Contract.Domain.Contract;
namespace PortFlow.Contract.Application;

// Owns F04 temporal data. Call writers only after locking the parent contract.
public sealed class ContractTimeline(ContractDbContext db)
{
    internal static LocalDate BusinessDate(Instant value) => value.InZone(DateTimeZoneProviders.Tzdb["Asia/Ho_Chi_Minh"]).Date;
    internal sealed record Terms(LocalDate EffectiveTo, PaymentTerms Payment, string? ServiceTerms);
    internal static int Order(AddendumType type) => type switch { AddendumType.EXTENSION => 0, AddendumType.PAYMENT_TERMS => 1, AddendumType.SERVICE_ADDITION => 2, _ => 3 };

    internal async Task<Terms> ProjectAsync(Guid id, LocalDate day, bool approved, Guid? exclude, Addendum? applying, CancellationToken ct)
    {
        var baselines = await db.Terms.AsNoTracking().Where(t => t.ContractId == id && t.SourceAddendumId == null).Take(2).ToListAsync(ct);
        if (baselines.Count != 1) throw Missing("Exactly one verified approved baseline is required");
        var baseline = baselines[0];
        if (baseline.ApplySequence is null) throw Missing("Legacy terms need verified reconciliation");
        var result = new Terms(baseline.EffectiveTo, new(baseline.PaymentDays, baseline.PaymentMethod, baseline.PaymentNote), baseline.ServiceTerms);
        var patches = await db.Addenda.AsNoTracking().Where(a => a.ContractId == id && a.Id != exclude && a.EffectiveFrom <= day &&
            (a.Status == AddendumStatus.APPLIED || approved && a.Status == AddendumStatus.APPROVED)).ToListAsync(ct);
        if (applying is not null) patches.Add(applying);
        foreach (var a in patches.OrderBy(a => a.EffectiveFrom).ThenBy(a => Order(a.Type)).ThenBy(a => a.Id))
            result = a.Changes switch { Extension e => result with { EffectiveTo = e.NewEffectiveTo!.Value }, PaymentTermsChange p => result with { Payment = p.ToTerms() }, _ => result };
        return result;
    }

    internal async Task CheckpointAsync(ContractEntity c, Addendum a, Instant now, CancellationToken ct)
    {
        var projected = await ProjectAsync(c.Id, a.EffectiveFrom, false, a.Id, a, ct);
        if (await db.Terms.AnyAsync(t => t.ContractId == c.Id && t.ApplySequence == null, ct)) throw Missing("Legacy terms need verified reconciliation");
        var sequence = (await db.Terms.Where(t => t.ContractId == c.Id).MaxAsync(t => t.ApplySequence, ct) ?? 0) + 1;
        db.Terms.Add(ContractTerms.Checkpoint(c.Id, a.EffectiveFrom, projected.EffectiveTo, projected.Payment, projected.ServiceTerms, a.Id, now, sequence));
    }

    internal async Task<ContractEntity> ForDocumentAsync(Addendum a, ContractEntity current, CancellationToken ct)
    {
        var artifact = await db.ApprovedDocuments.AsNoTracking().SingleOrDefaultAsync(d => d.DocumentType == "CONTRACT" && d.DocumentId == current.Id && d.Revision == current.Revision, ct)
            ?? throw Missing("Approved contract original is required to establish the addendum baseline");
        artifact.Read(); // Verify bytes/hash before trusting its associated snapshot.
        ContractPrintSnapshot source;
        try { source = JsonSerializer.Deserialize<ApprovedDocumentSnapshot>(artifact.SnapshotJson, JsonConfig.Options)?.Contract ?? throw Missing("Approved contract snapshot is unreadable"); }
        catch (JsonException) { throw Missing("Approved contract snapshot is unreadable"); }
        var terms = await ProjectAsync(current.Id, a.EffectiveFrom, true, a.Id, null, ct);
        var services = source.Services.Select(s => new ContractServiceLine(s.ServiceCode, s.Mandatory, s.ValidFrom, s.SourceAddendumId)).ToList();
        var additions = await db.Addenda.AsNoTracking().Where(x => x.ContractId == current.Id && x.Id != a.Id && x.EffectiveFrom <= a.EffectiveFrom &&
            x.Type == AddendumType.SERVICE_ADDITION && (x.Status == AddendumStatus.APPROVED || x.Status == AddendumStatus.APPLIED)).ToListAsync(ct);
        foreach (var addition in additions.OrderBy(x => x.EffectiveFrom))
            foreach (var s in ((ServiceAddition)addition.Changes).Services!) services.Add(new(s.ServiceCode, s.Mandatory, addition.EffectiveFrom, addition.Id));
        return current.DocumentProjection(new(source.CustomerId, source.Title, source.EffectiveFrom, terms.EffectiveTo, source.Value, source.Currency, terms.Payment, terms.ServiceTerms,
            services.Select(s => new ServiceRequest(s.ServiceCode, s.Mandatory)).ToList()), services);
    }

    internal async Task ActivateAsync(ContractEntity c, Instant now, CancellationToken ct)
    {
        if (await db.ActivePeriods.AnyAsync(p => p.ContractId == c.Id, ct)) return;
        if (c.ApprovedAt is null || c.RequiresESign && c.SignedAt is null) throw Missing("Activation evidence is incomplete");
        var from = c.EffectiveFrom;
        var ready = BusinessDate(c.RequiresESign ? c.SignedAt!.Value : c.ApprovedAt.Value);
        if (ready > from) from = ready;
        db.ActivePeriods.Add(new(c.Id, from, c.EffectiveTo, "ACTIVATION", null, now));
    }

    internal async Task ExtendAsync(ContractEntity c, Addendum a, LocalDate oldEnd, Instant now, CancellationToken ct)
    {
        var periods = await db.ActivePeriods.Where(p => p.ContractId == c.Id).OrderBy(p => p.ValidFrom).ToListAsync(ct);
        if (periods.Count == 0) throw Missing("Extension requires verified prior activation history");
        var last = periods[^1];
        if (a.EffectiveFrom <= oldEnd.PlusDays(1)) last.Extend(c.EffectiveTo);
        else db.ActivePeriods.Add(new(c.Id, a.EffectiveFrom, c.EffectiveTo, "EXTENSION", a.Id, now));
    }

    internal async Task CloseAsync(ContractEntity c, CancellationToken ct)
    {
        foreach (var p in await db.ActivePeriods.Where(p => p.ContractId == c.Id && p.ValidTo > c.CancelledOn!.Value).ToListAsync(ct)) p.Close(c.CancelledOn!.Value);
    }
    internal static DomainException Missing(string message) => new(ContractErrorCode.CTR_INVALID_STATE, message);
}