using Dapper;
using PortFlow.Shared.Persistence;
using Microsoft.EntityFrameworkCore;

using NodaTime;

using PortFlow.Contract.Api;
using PortFlow.Contract.Domain;
using PortFlow.Contract.Infrastructure;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Security;
using PortFlow.Shared.Web;
using PortFlow.Shared.Time;

namespace PortFlow.Contract.Application;

public sealed class ContractQueryService(ContractDbContext db, ContractReadRepository reads, IBusinessClock clock, ContractCustomerQuery customerReads, ContractTargetQuery targets, DbSession session) : IContractQuery
{
    public Task<IReadOnlyList<ContractTarget>> SearchAsync(string? q, Guid? department, CancellationToken ct = default) => targets.SearchAsync(q, department, ct);
    public Task<ContractTarget?> FindAsync(Guid id, CancellationToken ct = default) => targets.FindAsync(id, ct);
    public Task<ContractTarget?> TermsAtAsync(Guid id, LocalDate at, CancellationToken ct = default) => targets.TermsAtAsync(id, at, ct);

    public Task<ContractReminderCandidatesPage> GetReminderCandidatesAsync(LocalDate businessDate,
        LocalDate effectiveToFromInclusive, LocalDate effectiveToToInclusive,
        Guid? afterContractId = null, int limit = 100, CancellationToken ct = default) =>
        reads.ReminderCandidatesAsync(businessDate, effectiveToFromInclusive, effectiveToToInclusive, afterContractId, limit, ct);
    public Task<CustomerContracts> OverviewByCustomerAsync(Guid id, ICurrentUser actor, CancellationToken ct = default) => customerReads.OverviewByCustomerAsync(id, actor, ct);
    public Task<PageResponse<CustomerContract>> ListByCustomerAsync(Guid id, ICurrentUser actor, int page, int size, CancellationToken ct = default) => customerReads.ListByCustomerAsync(id, actor, page, size, ct);
    public Task<IReadOnlyList<Guid>> IdsByCustomerAsync(Guid id, ICurrentUser actor, CancellationToken ct = default) => customerReads.IdsByCustomerAsync(id, actor, ct);
    public Task<ContractSummary?> GetSummaryAsync(Guid id, CancellationToken ct = default) => reads.SummaryAsync(id, ct);
    public Task<Guid?> GetAddendumParentAsync(Guid id, CancellationToken ct = default) =>
        db.Addenda.AsNoTracking().Where(a => a.Id == id).Select(a => (Guid?)a.ContractId).SingleOrDefaultAsync(ct);

    public Task<Guid?> GetNotificationOwnerAsync(Guid id, CancellationToken ct = default) =>
        db.Contracts.AsNoTracking().Where(c => c.Id == id)
            .Select(c => c.SubmitterId ?? (Guid?)c.CreatedBy).SingleOrDefaultAsync(ct);

    public async Task<(Guid? OwnerId, string? Number)> GetAddendumNotificationInfoAsync(Guid addendumId, CancellationToken ct = default)
    {
        var row = await (from a in db.Addenda.AsNoTracking()
                         join c in db.Contracts.AsNoTracking() on a.ContractId equals c.Id
                         where a.Id == addendumId
                         select new { OwnerId = a.SubmitterId ?? (Guid?)a.CreatedBy ?? c.SubmitterId ?? (Guid?)c.CreatedBy, a.Number })
            .SingleOrDefaultAsync(ct);
        return row is null ? (null, null) : (row.OwnerId, row.Number);
    }

    public async Task<IReadOnlyList<DateRange>> GetEffectivePeriodsAsync(Guid id, DateRange period, CancellationToken ct = default)
    {
        var end = period.ToInclusive ?? throw new ArgumentException("A finite period is required", nameof(period));
        if (session.InTransaction)
        {
            // Keep the activation evidence and applied addenda stable during a consumer write.
            await (await session.OpenAsync(ct)).ExecuteAsync(new CommandDefinition(
                "SELECT id FROM contract.contract WHERE id=@id FOR SHARE", new { id },
                session.Transaction, cancellationToken: ct));
        }
        var periods = await EffectivePeriodsAsync(id, period.From, end, ct);
        return periods.Select(p => new DateRange(p.ValidFrom, p.ValidTo).Intersect(period)!).ToArray();
    }

    internal async Task<IReadOnlyList<ContractActivePeriod>> EffectivePeriodsAsync(Guid id, LocalDate from, LocalDate to, CancellationToken ct = default)
    {
        await EnsureReadyAsync(id, to, ct);
        var c = await reads.SummaryAsync(id, ct);
        if (c is null) return [];
        var periods = await db.ActivePeriods.AsNoTracking().Where(p => p.ContractId == id).OrderBy(p => p.ValidFrom).ToListAsync(ct);
        if (periods.Count == 0 && (c.Status is "ACTIVE" or "EXPIRED" || c.Status == "CANCELLED" && await db.Contracts.AnyAsync(x => x.Id == id && x.ActivatedAt != null, ct)))
            throw ContractTimeline.Missing("Thiếu lịch sử hiệu lực đã xác minh của hợp đồng.");
        return periods.Where(p => p.ValidFrom <= to && p.ValidTo >= from).ToList();
    }
    public async Task<bool> IsActiveThroughoutAsync(Guid id, DateRange period, CancellationToken ct = default)
    {
        if (period.ToInclusive is not { } end) return false;
        var periods = await EffectivePeriodsAsync(id, period.From, end, ct);
        var cursor = period.From;
        foreach (var p in periods) { if (p.ValidFrom > cursor) return false; if (p.ValidTo >= end) return true; if (p.ValidTo >= cursor) cursor = p.ValidTo.PlusDays(1); }
        return false;
    }
    public async Task<ContractSummary?> GetActiveAtAsync(Guid id, LocalDate? date, CancellationToken ct = default)
    {
        var day = date ?? clock.Today();
        return (await EffectivePeriodsAsync(id, day, day, ct)).Count > 0 ? await reads.SummaryAsync(id, ct) : null;
    }
    private async Task EnsureReadyAsync(Guid id, LocalDate day, CancellationToken ct)
    {
        var through = day < clock.Today() ? day : clock.Today();
        if (await db.Addenda.AsNoTracking().AnyAsync(a => a.ContractId == id && a.Status == AddendumStatus.APPROVED && a.EffectiveFrom <= through, ct))
            throw ContractTimeline.Missing("Cần áp dụng các phụ lục đã duyệt và đến ngày hiệu lực để xác định đầy đủ điều khoản.");
    }
    public async Task<ContractTermsDto?> GetTermsAtAsync(Guid id, LocalDate? date, CancellationToken ct = default)
    {
        var day = date ?? clock.Today();
        await EnsureReadyAsync(id, day, ct);
        if (await db.Terms.AnyAsync(x => x.ContractId == id && x.ValidFrom <= day && x.ApplySequence == null, ct)) throw ContractTimeline.Missing("Legacy terms need verified reconciliation");
        var t = await db.Terms.AsNoTracking().Where(t => t.ContractId == id && t.ValidFrom <= day).OrderByDescending(t => t.ValidFrom).ThenByDescending(t => t.ApplySequence).FirstOrDefaultAsync(ct);
        return t is null ? null : Dto(t);
    }

    public async Task<IReadOnlyList<ContractServiceDto>> GetServicesAtAsync(Guid id, LocalDate? date, CancellationToken ct = default)
    {
        var day = date ?? clock.Today();
        await EnsureReadyAsync(id, day, ct);
        var c = await db.Contracts.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct);
        if (c is null) return [];
        if (c.ApprovedAt is null)
        {
            if (c.Status is ContractStatus.APPROVED or ContractStatus.ACTIVE or ContractStatus.EXPIRED || c.Status == ContractStatus.CANCELLED && c.ActivatedAt is not null)
                throw ContractTimeline.Missing("Approved timestamp is missing; legacy service history cannot be inferred");
            return [];
        }
        if (day < c.EffectiveFrom || day < ContractTimeline.BusinessDate(c.ApprovedAt.Value)) return [];
        return c.Services.Where(s => s.AppliesOn(date ?? clock.Today())).Select(s => new ContractServiceDto(s.ServiceCode, s.Mandatory, s.ValidFrom, s.SourceAddendumId)).ToList();
    }

    public Task<IReadOnlyList<AddendumSummary>> ListAppliedAddendaAsync(Guid id, DateRange period, CancellationToken ct = default) => reads.AppliedAddendaAsync(id, period.From, period.ToInclusive, ct);
    public Task<IReadOnlyList<ContractSummary>> ListByCustomerAsync(Guid id, int limit, CancellationToken ct = default) => reads.ListByCustomerAsync(id, limit, ct);
    public Task<IReadOnlyDictionary<string, long>> CountByStatusAsync(Guid id, CancellationToken ct = default) => reads.CountByStatusAsync(id, ct);
    public async Task<Guid?> DepartmentOfAsync(Guid id, CancellationToken ct = default) => (await reads.SummaryAsync(id, ct))?.OwnerDepartmentId;
    public async Task<ContractVersionDiffDto> GetVersionDiffAsync(Guid id, int fromRevision, int toRevision, CancellationToken ct = default)
    {
        var a = await VersionAsync(id, fromRevision, ct);
        var b = await VersionAsync(id, toRevision, ct);
        return new(fromRevision, toRevision, ContractDiffService.Diff(a.SnapshotJson, b.SnapshotJson));
    }

    public Task<IReadOnlyList<ContractSummary>> ListExpiringAsync(LocalDate before, Guid? customerIdOrNull, CancellationToken ct = default) => reads.ListExpiringAsync(before, customerIdOrNull, ct);
    private async Task<ContractVersion> VersionAsync(Guid id, int revision, CancellationToken ct) => await db.Versions.AsNoTracking().FirstOrDefaultAsync(v => v.ContractId == id && v.Revision == revision, ct) ?? throw new DomainException(ContractErrorCode.CTR_NOT_FOUND, $"No version {revision} of the contract");
    public static ContractTermsDto Dto(ContractTerms t) => new(t.ContractId, t.ValidFrom, t.EffectiveTo, t.PaymentDays, t.PaymentMethod, t.PaymentNote, t.ServiceTerms, t.SourceAddendumId);
}
