using NodaTime;

using PortFlow.Shared.Audit;
using PortFlow.Pricing.Api;
using PortFlow.Pricing.Domain;
using PortFlow.Pricing.Infrastructure;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Security;

namespace PortFlow.Pricing.Application;

public sealed class PricingResolverService(
    PricingStore db,
    IServiceCatalogQuery catalog,
    PricingResolver resolver,
    PricingOptions options,
    ITransactionRunner tx,
    ICurrentUserProvider users,
    IAuditAppender audit) : IPricingResolver
{
    private static readonly HashSet<string> HistoricalStatuses = ["EFFECTIVE", "SUPERSEDED", "EXPIRED"];

    private sealed record MarkUsedRow(
        Guid Id,
        string Status,
        LocalDate ValidFrom,
        LocalDate? ValidTo,
        bool UsedInBilling,
        LocalDate? BilledThrough);
    private sealed record ContractWindow(
        Guid Id,
        Guid CustomerId,
        LocalDate EffectiveFrom,
        LocalDate EffectiveTo);

    private sealed record CandidateHeaderRow(
        Guid Id,
        string Scope,
        Guid? ScopeId,
        string ServiceType,
        int ListVersion,
        string Currency,
        string Status,
        LocalDate ValidFrom,
        LocalDate? ValidTo,
        Guid? SourceAddendumId);

    private sealed record CandidateLineRow(
        Guid PriceListId,
        string ServiceCode,
        decimal UnitPrice,
        string Uom,
        decimal MinQty);

    public async Task<Resolution> ResolveAsync(
        Guid contractId,
        IReadOnlyList<string> serviceCodes,
        LocalDate from,
        LocalDate to,
        CancellationToken ct = default)
    {
        if (from > to)
            throw new DomainException(PricingErrorCode.InvalidRange, "Ngày bắt đầu không được lớn hơn ngày kết thúc.");
        if (Period.Between(from, to, PeriodUnits.Days).Days > 366)
            throw new DomainException(SysErrorCode.SYS_VALIDATION, "Khoảng tra cứu tối đa 366 ngày.");

        var distinctCodes = serviceCodes
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => c.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var contract = await LookupContractWindowAsync(contractId, to, ct);
        if (contract is not null)
        {
            if (from < contract.EffectiveFrom || to > contract.EffectiveTo)
                throw new DomainException(PricingErrorCode.InvalidRange, "Kỳ xem giá phải nằm trong hiệu lực hợp đồng.");

            if (distinctCodes.Count == 0)
            {
                distinctCodes = await db.QueryAsync<string>(@"
                    SELECT service_code
                    FROM contract.contract_service
                    WHERE contract_id = @contractId
                      AND (valid_from IS NULL OR valid_from <= @to)
                    ORDER BY service_code",
                    new { contractId, to },
                    ct);
            }
        }

        if (distinctCodes.Count == 0)
            return new Resolution([], []);
        if (distinctCodes.Count > 100)
            throw new DomainException(SysErrorCode.SYS_VALIDATION, "Tối đa 100 mã dịch vụ mỗi lần tra cứu.");

        var catalogItems = await catalog.ByCodesAsync(distinctCodes, ct);
        foreach (var code in distinctCodes)
        {
            if (!catalogItems.ContainsKey(code))
                throw new DomainException(PricingErrorCode.NotFound, $"Không tìm thấy dịch vụ '{code}'.");
        }

        var serviceGroups = distinctCodes.ToDictionary(c => c, c => catalogItems[c].GroupCode);
        var groupCodes = serviceGroups.Values.Distinct().ToArray();
        var customerId = contract?.CustomerId;
        var candidates = await LoadCandidatesAsync(contractId, customerId, groupCodes, from, to, ct);

        var request = new ResolveRequest(contractId, customerId, serviceGroups, from, to, candidates, options.Priority);
        return resolver.Resolve(request);
    }

    public Task MarkUsedAsync(Guid priceListId, LocalDate billedThrough, CancellationToken ct = default) =>
        MarkUsedAsync([priceListId], billedThrough, ct);

    public Task MarkUsedAsync(
        IReadOnlyCollection<Guid> priceListIds,
        LocalDate billedThrough,
        CancellationToken ct = default) =>
        tx.ExecuteAsync(async token =>
        {
            var ids = priceListIds.Distinct().Order().ToArray();
            if (ids.Length == 0)
                return;

            var published = await db.QueryAsync<Guid>(@"
                SELECT id
                FROM pricing.price_list
                WHERE id = ANY(@ids)
                  AND status IN ('EFFECTIVE', 'SUPERSEDED', 'EXPIRED')",
                new { ids },
                token);
            if (published.Count != ids.Length)
                throw new DomainException(PricingErrorCode.InvalidRange, "Chỉ được đánh dấu sử dụng cho bảng giá đã từng có hiệu lực.");

            // Lock price lists in deterministic UUID order to prevent deadlocks when Billing marks multiple sources.
            await db.LockRowsAsync(ids, token);

            var currentUser = users.Current();
            var actor = currentUser.Id;
            var actorName = string.IsNullOrWhiteSpace(currentUser.FullName) ? "Hệ thống" : currentUser.FullName;
            foreach (var id in ids)
            {
                var p = await db.QuerySingleOrDefaultAsync<MarkUsedRow>(@"
                    SELECT id, status, valid_from AS ValidFrom, valid_to AS ValidTo,
                           used_in_billing AS UsedInBilling, billed_through AS BilledThrough
                    FROM pricing.price_list
                    WHERE id = @id",
                    new { id },
                    token) ?? throw new DomainException(PricingErrorCode.NotFound, "Không tìm thấy bảng giá.");

                if (!HistoricalStatuses.Contains(p.Status) || billedThrough < p.ValidFrom)
                    throw new DomainException(PricingErrorCode.InvalidRange, "Ngày tính tiền không thuộc kỳ hiệu lực của bảng giá.");

                // A billing period spanning versions bills each price list only through its own last valid day.
                var effectiveThrough = p.ValidTo is { } end && end < billedThrough ? end : billedThrough;
                var nextBilledThrough = p.BilledThrough is null || p.BilledThrough < effectiveThrough
                    ? effectiveThrough
                    : p.BilledThrough;

                var before = await db.SnapshotAsync(id, token);
                await db.ExecuteAsync(@"
                    UPDATE pricing.price_list
                    SET used_in_billing = true,
                        billed_through = @nextBilledThrough,
                        version = version + 1,
                        updated_at = now(),
                        updated_by = @actor
                    WHERE id = @id",
                    new { id, nextBilledThrough, actor },
                    token);
                await db.RecordAuditAsync(id, actor, "BILLING_USED", token, beforeSnapshot: before);
                await audit.AppendAsync(new(AuditKind.BUSINESS, actor == Guid.Empty ? null : actor, actorName,
                    "PRICE_LIST", id, "PRICE_LIST", id, "PRICE_LIST_BILLING_USED",
                    FromStatus: p.Status, ToStatus: p.Status,
                    Payload: new { billedThrough = nextBilledThrough }), token);
            }
        }, ct);

    private async Task<ContractWindow?> LookupContractWindowAsync(Guid contractId, LocalDate atDate, CancellationToken ct)
    {
        var tableExists = await db.QuerySingleOrDefaultAsync<string?>(
            "SELECT to_regclass('contract.contract')::text",
            ct: ct);
        if (tableExists is null)
            return null;

        var contract = await db.QuerySingleOrDefaultAsync<ContractWindow>(@"
            SELECT id,
                   customer_id AS CustomerId,
                   effective_from AS EffectiveFrom,
                   effective_to AS EffectiveTo
            FROM contract.contract
            WHERE id = @contractId",
            new { contractId },
            ct);
        if (contract is null)
            return null;

        var termEnd = await db.QuerySingleOrDefaultAsync<LocalDate?>(@"
            SELECT effective_to
            FROM contract.contract_terms
            WHERE contract_id = @contractId
              AND valid_from <= @atDate
            ORDER BY valid_from DESC, created_at DESC, id DESC
            LIMIT 1",
            new { contractId, atDate },
            ct);

        return termEnd is { } end ? contract with { EffectiveTo = end } : contract;
    }

    private async Task<List<PriceListSnapshot>> LoadCandidatesAsync(
        Guid contractId,
        Guid? customerId,
        string[] groupCodes,
        LocalDate from,
        LocalDate to,
        CancellationToken ct)
    {
        var headers = await db.QueryAsync<CandidateHeaderRow>(@"
            SELECT id, scope, scope_id AS ScopeId, service_type AS ServiceType,
                   list_version AS ListVersion, currency, status,
                   valid_from AS ValidFrom, valid_to AS ValidTo,
                   source_addendum_id AS SourceAddendumId
            FROM pricing.price_list
            WHERE status IN ('EFFECTIVE', 'SUPERSEDED', 'EXPIRED')
              AND daterange(valid_from, valid_to, '[]') && daterange(@from, @to, '[]')
              AND (
                    (scope = 'CONTRACT' AND scope_id = @contractId AND service_type = ANY(@groupCodes))
                 OR (@customerId::uuid IS NOT NULL AND scope = 'CUSTOMER' AND scope_id = @customerId AND service_type = ANY(@groupCodes))
                 OR (scope = 'SERVICE_GROUP' AND service_type = ANY(@groupCodes))
                 OR (scope = 'GLOBAL' AND service_type = '*')
              )",
            new { contractId, customerId, groupCodes, from, to },
            ct);

        if (headers.Count == 0)
            return [];

        var ids = headers.Select(h => h.Id).ToArray();
        var lines = await db.QueryAsync<CandidateLineRow>(@"
            SELECT price_list_id AS PriceListId, service_code AS ServiceCode,
                   unit_price AS UnitPrice, uom, min_qty AS MinQty
            FROM pricing.price_list_line
            WHERE price_list_id = ANY(@ids)",
            new { ids },
            ct);

        var linesByList = lines
            .GroupBy(l => l.PriceListId)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyDictionary<string, PriceLineSnapshot>)g.ToDictionary(
                    x => x.ServiceCode,
                    x => new PriceLineSnapshot(x.ServiceCode, x.UnitPrice, x.Uom, x.MinQty)));

        return headers.Select(h => new PriceListSnapshot(
            h.Id,
            h.Scope,
            h.ScopeId,
            h.ServiceType,
            h.ListVersion,
            h.Currency,
            h.Status,
            h.ValidFrom,
            h.ValidTo,
            h.SourceAddendumId,
            linesByList.GetValueOrDefault(h.Id) ?? new Dictionary<string, PriceLineSnapshot>())).ToList();
    }
}
