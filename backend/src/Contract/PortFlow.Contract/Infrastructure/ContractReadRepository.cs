using Microsoft.EntityFrameworkCore;

using NodaTime;

using PortFlow.Contract.Api;
using PortFlow.Contract.Domain;
using PortFlow.Shared.Domain;

using ContractEntity = PortFlow.Contract.Domain.Contract;

namespace PortFlow.Contract.Infrastructure;

public sealed class ContractReadRepository(ContractDbContext db)
{
    public sealed record Filter(Guid? CustomerId, string? Status, string? Q, int? ExpiringWithinDays);
    public sealed record Row(ContractSummary Summary, int Revision, Instant UpdatedAt);
    public sealed record Page(IReadOnlyList<Row> Rows, long Total);
    private IQueryable<ContractEntity> All => db.Contracts.AsNoTracking().IgnoreAutoIncludes();

    public static ContractSummary SummaryOf(ContractEntity c) => new(c.Id, c.Number, c.CustomerId, c.Title, c.Status.ToString(), c.EffectiveFrom, c.EffectiveTo, c.Value, c.Currency, c.OwnerDepartmentId, c.RequiresESign, c.SigningState.ToString());
    public async Task<ContractSummary?> SummaryAsync(Guid id, CancellationToken ct = default)
    {
        var c = await All.FirstOrDefaultAsync(c => c.Id == id, ct);
        return c is null ? null : SummaryOf(c);
    }

    public async Task<Page> SearchAsync(Filter f, Guid? dept, LocalDate today, int page, int size, CancellationToken ct)
    {
        var q = All;
        if (f.CustomerId is { } customer)
            q = q.Where(c => c.CustomerId == customer);
        if (!string.IsNullOrWhiteSpace(f.Status))
        {
            var states = f.Status.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).Select(s => Enum.TryParse<ContractStatus>(s, out var v) ? v : (ContractStatus)(-1)).ToArray();
            q = q.Where(c => states.Contains(c.Status));
        }

        if (!string.IsNullOrWhiteSpace(f.Q))
        {
            var pattern = "%" + f.Q.Trim().Replace("%", @"\%").Replace("_", @"\_") + "%";
            q = q.Where(c => EF.Functions.ILike(c.Number, pattern) || EF.Functions.ILike(c.Title, pattern));
        }

        if (f.ExpiringWithinDays is { } days)
        {
            var end = today.PlusDays(days);
            q = q.Where(c => c.Status == ContractStatus.ACTIVE && c.EffectiveTo >= today && c.EffectiveTo <= end);
        }

        if (dept is { } d)
            q = q.Where(c => c.OwnerDepartmentId == d);
        var total = await q.LongCountAsync(ct);
        var rows = await q.OrderByDescending(c => c.UpdatedAt).ThenBy(c => c.Id).Skip(checked(page * size)).Take(size).ToListAsync(ct);
        return new(rows.Select(c => new Row(SummaryOf(c), c.Revision, c.UpdatedAt)).ToList(), total);
    }

    public async Task<IReadOnlyList<ContractSummary>> ListByCustomerAsync(Guid id, int limit, CancellationToken ct = default) => (await All.Where(c => c.CustomerId == id).OrderByDescending(c => c.UpdatedAt).Take(limit).ToListAsync(ct)).Select(SummaryOf).ToList();
    public async Task<IReadOnlyDictionary<string, long>> CountByStatusAsync(Guid id, CancellationToken ct = default)
    {
        var rows = await All.Where(c => c.CustomerId == id).GroupBy(c => c.Status).Select(g => new { Status = g.Key, Count = g.LongCount() }).ToListAsync(ct);
        return rows.OrderBy(r => r.Status.ToString(), StringComparer.Ordinal).ToDictionary(r => r.Status.ToString(), r => r.Count);
    }

    public async Task<IReadOnlyList<ContractSummary>> ListExpiringAsync(LocalDate before, Guid? customerId, CancellationToken ct = default) => (await All.Where(c => c.Status == ContractStatus.ACTIVE && c.EffectiveTo < before && (customerId == null || c.CustomerId == customerId)).OrderBy(c => c.EffectiveTo).ThenBy(c => c.Id).ToListAsync(ct)).Select(SummaryOf).ToList();
    public async Task<IReadOnlyList<Guid>> DueForActivationAsync(LocalDate today, int limit, CancellationToken ct) => (await All.Where(c => c.Status == ContractStatus.APPROVED && c.EffectiveFrom <= today && today <= c.EffectiveTo && (!c.RequiresESign || c.SigningState == SigningState.SIGNED)).OrderBy(c => c.EffectiveFrom).ThenBy(c => c.Id).Select(c => c.Id).Take(limit).ToListAsync(ct));
    public async Task<IReadOnlyList<Guid>> DueForExpiryAsync(LocalDate today, int limit, CancellationToken ct) => await All.Where(c => c.Status == ContractStatus.ACTIVE && c.EffectiveTo < today).OrderBy(c => c.EffectiveTo).ThenBy(c => c.Id).Select(c => c.Id).Take(limit).ToListAsync(ct);
    public async Task<IReadOnlyList<Guid>> DueAddendaAsync(LocalDate today, int limit, CancellationToken ct) => await db.Addenda.AsNoTracking().Where(a => a.Status == AddendumStatus.APPROVED && a.EffectiveFrom <= today).OrderBy(a => a.EffectiveFrom)
        .ThenBy(a => a.Type == AddendumType.EXTENSION ? 0 : a.Type == AddendumType.PAYMENT_TERMS ? 1 : a.Type == AddendumType.SERVICE_ADDITION ? 2 : 3).ThenBy(a => a.Id).Select(a => a.Id).Take(limit).ToListAsync(ct);
    public async Task<IReadOnlyList<ExpiringContract>> ExpiringOnAsync(LocalDate target, LocalDate today, CancellationToken ct) => (await All.Where(c => c.Status == ContractStatus.ACTIVE && c.EffectiveTo == target).OrderBy(c => c.Number).ToListAsync(ct)).Select(c => new ExpiringContract(c.Id, c.Number, c.CustomerId, c.EffectiveTo, Period.DaysBetween(today, c.EffectiveTo), c.OwnerDepartmentId, c.SubmitterId)).ToList();
    public async Task<IReadOnlyList<AddendumSummary>> AppliedAddendaAsync(Guid id, LocalDate from, LocalDate? to, CancellationToken ct) => (await db.Addenda.AsNoTracking().Where(a => a.ContractId == id && a.Status == AddendumStatus.APPLIED && a.EffectiveFrom >= from && (to == null || a.EffectiveFrom <= to)).OrderBy(a => a.EffectiveFrom).ThenBy(a => a.Seq).ToListAsync(ct)).Select(a => new AddendumSummary(a.Id, a.Number, a.ContractId, a.Type.ToString(), a.EffectiveFrom, a.Status.ToString(), a.AppliedAt)).ToList();
    public async Task<ContractReminderCandidatesPage> ReminderCandidatesAsync(LocalDate businessDate,
        LocalDate fromInclusive, LocalDate toInclusive, Guid? afterContractId, int limit, CancellationToken ct)
    {
        if (fromInclusive > toInclusive || limit is < 1 or > 100)
            throw new DomainException(SysErrorCode.SYS_VALIDATION,
                "Reminder expiration bounds must be ordered and limit must be between 1 and 100");
        var horizon = businessDate.PlusDays(30);
        var query = All.Where(c => c.Status == ContractStatus.ACTIVE
            && c.EffectiveFrom <= businessDate && c.EffectiveTo > businessDate && c.EffectiveTo <= horizon
            && c.EffectiveTo >= fromInclusive && c.EffectiveTo <= toInclusive
            && (!c.RequiresESign || c.SigningState == SigningState.SIGNED)
            && db.ActivePeriods.Any(p => p.ContractId == c.Id && p.ValidFrom <= businessDate && p.ValidTo >= businessDate)
            && !db.Addenda.Any(a => a.ContractId == c.Id && a.Type == AddendumType.EXTENSION
                && a.Status == AddendumStatus.APPROVED && a.EffectiveFrom <= businessDate));
        if (afterContractId is { } cursor)
            query = query.Where(c => c.Id.CompareTo(cursor) > 0);
        // One extra row distinguishes a full last page from a page that actually has a successor.
        var rows = await query.OrderBy(c => c.Id).Select(c => new
        {
            c.Id, c.Number, c.CustomerId, c.EffectiveTo, OwnerId = c.SubmitterId ?? c.CreatedBy, c.OwnerDepartmentId,
        }).Take(limit + 1).ToListAsync(ct);
        var items = rows.Take(limit).Select(c => new ContractReminderCandidate(c.Id, c.Number, c.CustomerId,
            c.EffectiveTo, Period.DaysBetween(businessDate, c.EffectiveTo), c.OwnerId, c.OwnerDepartmentId)).ToList();
        return new(items, rows.Count > limit ? items[^1].ContractId : null);
    }

    // Legacy internal convenience helper. F11 uses GetReminderCandidatesAsync with explicit bounds/cursor.
    internal async Task<IReadOnlyList<ExpiringContract>> ExpiringWithinAsync(LocalDate today, int days, CancellationToken ct)
    {
        if (days < 1) return [];
        var end = today.PlusDays(days);
        var rows = await All.Where(c => c.Status == ContractStatus.ACTIVE && c.EffectiveTo > today && c.EffectiveTo <= end
            && db.ActivePeriods.Any(p => p.ContractId == c.Id && p.ValidFrom <= today && p.ValidTo >= today)
            && !db.Addenda.Any(a => a.ContractId == c.Id && a.Type == AddendumType.EXTENSION && a.Status == AddendumStatus.APPROVED && a.EffectiveFrom <= today))
            .OrderBy(c => c.EffectiveTo).ThenBy(c => c.Id).ToListAsync(ct);
        return rows.Select(c => new ExpiringContract(c.Id, c.Number, c.CustomerId, c.EffectiveTo, Period.DaysBetween(today, c.EffectiveTo), c.OwnerDepartmentId, c.SubmitterId)).ToList();
    }

}