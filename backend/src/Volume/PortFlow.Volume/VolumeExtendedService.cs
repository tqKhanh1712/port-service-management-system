using Microsoft.EntityFrameworkCore;
using PortFlow.Shared.Audit;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Security;

namespace PortFlow.Volume;

public sealed record RecordListQuery(string? ServiceCode, VolumeRecordStatus? Status, DateOnly? From, DateOnly? To, bool OnlyDiscrepancies = false, int Page = 1, int Size = 50);
public sealed record RecordPage(IReadOnlyList<RecordResponse> Items, int Page, int Size, int Total);
public sealed record ConfirmRecordsRequest(IReadOnlyList<Guid>? RecordIds = null, bool All = false, string? Note = null);
public sealed record ConfirmRecordsResult(int Confirmed);
public sealed record UpdateRecordRequest(string ServiceCode, DateOnly OccurredOn, decimal Quantity, string Uom, string? Note, long Version, decimal? CustomerReportedQuantity = null);
public sealed record ServiceDailyTotal(string ServiceCode, string Uom, decimal Total, IReadOnlyList<DailyQuantity> Daily);
public sealed record DailyQuantity(string ServiceCode, DateOnly Date, decimal Quantity, string Uom);
public sealed record ServiceTotal(string ServiceCode, string Uom, decimal Quantity);
public sealed record VolumeSummary(Guid PeriodId, PeriodStatus Status, int LockSeq, IReadOnlyList<ServiceDailyTotal> Services);
public sealed record LockHistoryItem(long Id, Guid PeriodId, string Action, int LockSeq, Guid? ActorId, string? Reason, Guid? ReferenceId, DateTimeOffset At);
public sealed record LockedPeriodView(Guid Id, Guid ContractId, Guid CustomerId, DateOnly PeriodFrom, DateOnly PeriodTo, int LockSeq);

/// <summary>Public read contract for Billing and other modules; callers cannot read an unlocked period as billable.</summary>
public interface IVolumeQuery
{
    Task<LockedPeriodView> GetLockedPeriodAsync(Guid periodId, CancellationToken ct = default);
    Task<IReadOnlyList<DailyQuantity>> AggregateDailyAsync(Guid periodId, CancellationToken ct = default);
    Task<decimal> SumAsync(Guid periodId, string serviceCode, DateOnly from, DateOnly to, CancellationToken ct = default);
    Task<IReadOnlyList<ServiceTotal>> HistoryAsync(Guid contractId, string serviceCode, int lastNPeriods, CancellationToken ct = default);
}

public sealed class VolumeExtendedService(
    VolumeDbContext db,
    ITransactionRunner tx,
    IServiceCatalogQuery catalog,
    IAuditAppender audit,
    VolumeContractRecords eligibility,
    ICurrentUserProvider users) : IVolumeQuery
{
    public async Task<RecordPage> ListRecordsAsync(Guid periodId, RecordListQuery query, CancellationToken ct)
    {
        var page = Math.Max(1, query.Page);
        var size = Math.Clamp(query.Size, 1, 200);
        var records = db.Records.AsNoTracking().Where(x => x.PeriodId == periodId);
        if (!string.IsNullOrWhiteSpace(query.ServiceCode)) records = records.Where(x => x.ServiceCode == query.ServiceCode);
        if (query.Status is not null) records = records.Where(x => x.Status == query.Status);
        if (query.From is not null) records = records.Where(x => x.OccurredOn >= query.From);
        if (query.To is not null) records = records.Where(x => x.OccurredOn <= query.To);
        if (query.OnlyDiscrepancies) records = records.Where(x => x.CustomerReportedQuantity != null && x.Quantity != x.CustomerReportedQuantity);

        var total = await records.CountAsync(ct);
        var rows = await records.OrderBy(x => x.OccurredOn).ThenBy(x => x.Id)
            .Skip((page - 1) * size).Take(size).ToListAsync(ct);
        return new(rows.Select(Map).ToArray(), page, size, total);
    }

    public Task<ConfirmRecordsResult> ConfirmAsync(Guid periodId, ConfirmRecordsRequest request, CancellationToken ct) =>
        tx.ExecuteAsync(async token =>
        {
            var period = await LockPeriodAsync(periodId, token);
            if (!period.CanEdit) throw VolumeErrors.Exception(VolumeErrors.PeriodLocked);
            var ids = request.RecordIds?.Distinct().ToArray() ?? [];
            if (!request.All && ids.Length == 0) throw VolumeErrors.Invalid("Supply recordIds or set all=true");

            var pending = db.Records.Where(x => x.PeriodId == periodId && x.Status == VolumeRecordStatus.PENDING_RECONCILE);
            var rows = request.All ? await pending.ToListAsync(token) : await pending.Where(x => ids.Contains(x.Id)).ToListAsync(token);
            if (!request.All && rows.Count != ids.Length) throw VolumeErrors.Invalid("One or more records are not pending reconciliation");
            var user = users.Current();
            foreach (var row in rows) row.Confirm(user.Id, user.FullName, request.Note);
            if (rows.Count > 0)
            {
                period.ClearSignature();
                var parentIds = rows.Where(r => r.ParentRecordId is not null).Select(r => r.ParentRecordId!.Value).Distinct().ToArray();
                var parents = parentIds.Length > 0
                    ? await db.Records.AsNoTracking().Where(x => parentIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, token)
                    : new Dictionary<Guid, VolumeRecord>();
                await db.SaveChangesAsync(token);
                var pairs = rows
                    .Where(r => r.ParentRecordId is { } pid && parents.ContainsKey(pid))
                    .Select(r =>
                    {
                        var p = parents[r.ParentRecordId!.Value];
                        return new
                        {
                            requestRecordId = p.Id,
                            actualRecordId = r.Id,
                            serviceCode = r.ServiceCode,
                            requestedQuantity = p.Quantity,
                            actualQuantity = r.Quantity,
                            difference = r.Quantity - p.Quantity,
                            requestedBy = p.CreatedByName,
                            actualBy = r.CreatedByName,
                            reconciledBy = user.FullName,
                        };
                    }).ToArray();
                await audit.AppendAsync(new(AuditKind.BUSINESS, user.Id, user.FullName, "VOLUME_PERIOD", periodId,
                    "VOLUME_PERIOD", periodId, "RECORDS_CONFIRMED",
                    Note: string.IsNullOrWhiteSpace(request.Note) ? $"Ký xác nhận đối soát {rows.Count} dòng bởi {user.FullName}" : request.Note,
                    Payload: new { recordIds = rows.Select(x => x.Id), count = rows.Count, confirmedBy = user.FullName, reconciledPairs = pairs }), token);
            }
            return new ConfirmRecordsResult(rows.Count);
        }, ct);

    public Task<RecordResponse> UpdateRecordAsync(Guid periodId, Guid recordId, UpdateRecordRequest request, CancellationToken ct) =>
        tx.ExecuteAsync(async token =>
        {
            var period = await LockPeriodAsync(periodId, token);
            if (!period.CanEdit) throw VolumeErrors.Exception(VolumeErrors.PeriodLocked);
            var record = await db.Records.SingleOrDefaultAsync(x => x.Id == recordId && x.PeriodId == periodId, token)
                ?? throw VolumeErrors.Exception(VolumeErrors.RecordNotFound);
            (await eligibility.LoadAsync(period, token)).Require(request.OccurredOn, request.ServiceCode);
            var expectedUom = await catalog.GetUomAsync(request.ServiceCode, token)
                ?? throw VolumeErrors.Exception(VolumeErrors.UnknownService);
            if (!string.Equals(expectedUom, request.Uom, StringComparison.OrdinalIgnoreCase))
                throw VolumeErrors.Exception(VolumeErrors.UomMismatch);

            var before = new { record.ServiceCode, record.OccurredOn, record.Quantity, record.CustomerReportedQuantity, record.Uom, record.Status, record.Note };
            record.Update(request.ServiceCode, request.OccurredOn, request.Quantity, expectedUom, record.Status, request.Note, request.CustomerReportedQuantity);
            period.ClearSignature();
            db.Entry(record).Property(x => x.Version).OriginalValue = request.Version;
            try { await db.SaveChangesAsync(token); }
            catch (DbUpdateConcurrencyException) { throw VolumeErrors.Exception(VolumeErrors.VersionConflict); }

            var user = users.Current();
            await audit.AppendAsync(new(AuditKind.BUSINESS, user.Id, user.FullName, "VOLUME_RECORD", record.Id,
                "VOLUME_PERIOD", periodId, "RECORD_UPDATED", Before: before,
                After: new { record.ServiceCode, record.OccurredOn, record.Quantity, record.CustomerReportedQuantity, record.Uom, record.Status, record.Note }), token);
            return Map(record);
        }, ct);

    public Task DeleteRecordAsync(Guid periodId, Guid recordId, CancellationToken ct) => tx.ExecuteAsync(async token =>
    {
        var period = await LockPeriodAsync(periodId, token);
        if (!period.CanEdit) throw VolumeErrors.Exception(VolumeErrors.PeriodLocked);
        var record = await db.Records.SingleOrDefaultAsync(x => x.Id == recordId && x.PeriodId == periodId, token)
            ?? throw VolumeErrors.Exception(VolumeErrors.RecordNotFound);
        if (await db.Records.AnyAsync(x => x.PeriodId == periodId && x.ParentRecordId == recordId, token))
            throw VolumeErrors.Invalid("Cần xóa bản ghi thực tế liên kết trước khi xóa bản ghi yêu cầu.");
        var before = new { record.ServiceCode, record.OccurredOn, record.Quantity, record.Uom, record.Status, record.Reference };
        db.Records.Remove(record);
        period.ClearSignature();
        await db.SaveChangesAsync(token);
        var user = users.Current();
        await audit.AppendAsync(new(AuditKind.BUSINESS, user.Id, user.FullName, "VOLUME_RECORD", record.Id,
            "VOLUME_PERIOD", periodId, "RECORD_DELETED", Before: before), token);
    }, ct);

    public Task DeletePeriodAsync(Guid periodId, CancellationToken ct) => tx.ExecuteAsync(async token =>
    {
        var period = await LockPeriodAsync(periodId, token);
        if (period.Status != PeriodStatus.OPEN || period.LockSeq != 0)
            throw VolumeErrors.Exception(VolumeErrors.PeriodDeleteNotAllowed);
        if (await db.Records.AnyAsync(x => x.PeriodId == periodId, token))
            throw VolumeErrors.Exception(VolumeErrors.PeriodNotEmpty);
        db.Periods.Remove(period);
        await db.SaveChangesAsync(token);
        var user = users.Current();
        await audit.AppendAsync(new(AuditKind.BUSINESS, user.Id, user.FullName, "VOLUME_PERIOD", periodId,
            "VOLUME_PERIOD", periodId, "PERIOD_DELETED"), token);
    }, ct);

    public async Task<VolumeSummary> SummaryAsync(Guid periodId, bool includeDaily, CancellationToken ct)
    {
        var period = await db.Periods.AsNoTracking().SingleOrDefaultAsync(x => x.Id == periodId, ct)
            ?? throw VolumeErrors.Exception(VolumeErrors.PeriodNotFound);
        var grouped = await db.Records.AsNoTracking().Where(x => x.PeriodId == periodId && x.RecordKind != VolumeRecordKind.REQUEST)
            .GroupBy(x => new { x.ServiceCode, x.Uom })
            .Select(g => new { g.Key.ServiceCode, g.Key.Uom, Total = g.Sum(x => x.Quantity) })
            .ToListAsync(ct);
        var dailyRows = includeDaily
            ? (await db.Records.AsNoTracking().Where(x => x.PeriodId == periodId && x.RecordKind != VolumeRecordKind.REQUEST)
                .GroupBy(x => new { x.ServiceCode, x.Uom, x.OccurredOn })
                .Select(g => new { g.Key.ServiceCode, g.Key.Uom, Date = g.Key.OccurredOn, Quantity = g.Sum(x => x.Quantity) })
                .OrderBy(x => x.Date).ThenBy(x => x.ServiceCode).ToListAsync(ct))
                .Select(x => new DailyQuantity(x.ServiceCode, x.Date, x.Quantity, x.Uom)).ToList()
            : [];
        var services = grouped.Select(group => new ServiceDailyTotal(group.ServiceCode, group.Uom, group.Total,
            dailyRows.Where(x => x.ServiceCode == group.ServiceCode && x.Uom == group.Uom).ToArray())).ToArray();
        return new(period.Id, period.Status, period.LockSeq, services);
    }

    public async Task<IReadOnlyList<LockHistoryItem>> LockHistoryAsync(Guid periodId, CancellationToken ct)
    {
        if (!await db.Periods.AnyAsync(x => x.Id == periodId, ct)) throw VolumeErrors.Exception(VolumeErrors.PeriodNotFound);
        return await db.LockHistory.AsNoTracking().Where(x => x.PeriodId == periodId).OrderBy(x => x.At).ThenBy(x => x.Id)
            .Select(x => new LockHistoryItem(x.Id, x.PeriodId, x.Action, x.LockSeq, x.ActorId, x.Reason, x.ReferenceId, x.At))
            .ToListAsync(ct);
    }

    public async Task<LockedPeriodView> GetLockedPeriodAsync(Guid periodId, CancellationToken ct = default)
    {
        tx.RequireTransaction();
        var period = await db.Periods.FromSqlInterpolated($"SELECT * FROM volume.volume_period WHERE id = {periodId} FOR SHARE")
            .AsNoTracking().SingleOrDefaultAsync(ct)
            ?? throw VolumeErrors.Exception(VolumeErrors.PeriodNotFound);
        if (period.Status != PeriodStatus.LOCKED) throw VolumeErrors.Exception(VolumeErrors.PeriodNotLocked);
        return new(period.Id, period.ContractId, period.CustomerId, period.PeriodFrom, period.PeriodTo, period.LockSeq);
    }

    public async Task<IReadOnlyList<DailyQuantity>> AggregateDailyAsync(Guid periodId, CancellationToken ct = default)
    {
        tx.RequireTransaction();
        _ = await GetLockedPeriodAsync(periodId, ct);
        var rows = await db.Records.AsNoTracking().Where(x => x.PeriodId == periodId && x.Status == VolumeRecordStatus.CONFIRMED && x.RecordKind != VolumeRecordKind.REQUEST)
            .GroupBy(x => new { x.ServiceCode, x.Uom, x.OccurredOn })
            .Select(g => new { g.Key.ServiceCode, g.Key.Uom, Date = g.Key.OccurredOn, Quantity = g.Sum(x => x.Quantity) })
            .OrderBy(x => x.Date).ThenBy(x => x.ServiceCode).ToListAsync(ct);
        return rows.Select(x => new DailyQuantity(x.ServiceCode, x.Date, x.Quantity, x.Uom)).ToList();
    }

    public async Task<decimal> SumAsync(Guid periodId, string serviceCode, DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        if (from > to) throw VolumeErrors.Invalid("Date range is invalid");
        tx.RequireTransaction();
        _ = await GetLockedPeriodAsync(periodId, ct);
        return await db.Records.AsNoTracking().Where(x => x.PeriodId == periodId && x.ServiceCode == serviceCode &&
                x.Status == VolumeRecordStatus.CONFIRMED && x.RecordKind != VolumeRecordKind.REQUEST && x.OccurredOn >= from && x.OccurredOn <= to)
            .SumAsync(x => (decimal?)x.Quantity, ct) ?? 0m;
    }

    public async Task<IReadOnlyList<ServiceTotal>> HistoryAsync(Guid contractId, string serviceCode, int lastNPeriods, CancellationToken ct = default)
    {
        if (lastNPeriods is < 1 or > 100) throw VolumeErrors.Invalid("lastNPeriods must be between 1 and 100");
        var periods = await db.Periods.AsNoTracking().Where(x => x.ContractId == contractId && x.Status == PeriodStatus.LOCKED)
            .OrderByDescending(x => x.PeriodTo).Take(lastNPeriods).Select(x => x.Id).ToListAsync(ct);
        return await db.Records.AsNoTracking().Where(x => periods.Contains(x.PeriodId) && x.ServiceCode == serviceCode && x.Status == VolumeRecordStatus.CONFIRMED && x.RecordKind != VolumeRecordKind.REQUEST)
            .GroupBy(x => x.Uom).Select(g => new ServiceTotal(serviceCode, g.Key, g.Sum(x => x.Quantity))).ToListAsync(ct);
    }

    private async Task<VolumePeriod> LockPeriodAsync(Guid periodId, CancellationToken ct) =>
        await db.Periods.FromSqlInterpolated($"SELECT * FROM volume.volume_period WHERE id = {periodId} FOR UPDATE")
            .SingleOrDefaultAsync(ct) ?? throw VolumeErrors.Exception(VolumeErrors.PeriodNotFound);

    private static RecordResponse Map(VolumeRecord record) => VolumeService.ToResponse(record);
}
