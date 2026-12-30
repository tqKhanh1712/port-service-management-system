using System.Text.Json;

using NodaTime;

using PortFlow.Contract.Api;
using PortFlow.Pricing.Api;
using PortFlow.Pricing.Domain;
using PortFlow.Pricing.Infrastructure;
using PortFlow.Shared.Config;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Persistence;

namespace PortFlow.Pricing.Application;

/// <summary>
/// Captures immutable price and tax snapshots for Billing within the caller's transaction,
/// acquires chain and row locks in deterministic order, and records usage evidence in <c>pricing.price_usage</c>.
/// </summary>
public sealed class PricingSnapshotService(
    IPricingResolver resolver,
    CatalogService catalog,
    PricingStore db,
    IContractQuery contracts,
    IPriceAddendumQuery addenda,
    ITransactionRunner tx) : IPricingSnapshotService
{
    private sealed record PriceListWindow(Guid Id, LocalDate ValidFrom, LocalDate? ValidTo);

    private sealed record UsageRow(
        Guid ContractId,
        LocalDate ValidFrom,
        LocalDate ValidTo,
        string[] RequestedServices);

    public async Task<IReadOnlyList<BillablePriceSnapshot>> CaptureAsync(
        Guid billingDocumentId, Guid contractId, IReadOnlyList<string> serviceCodes,
        LocalDate from, LocalDate to, CancellationToken ct = default)
    {
        tx.RequireTransaction();
        var requested = serviceCodes.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim())
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var existing = await LoadExistingUsageAsync(billingDocumentId, contractId, requested, from, to, ct);
        if (existing is not null) return existing;

        var periods = await contracts.GetEffectivePeriodsAsync(contractId, new(from, to), ct);
        var services = await contracts.GetServicesAtAsync(contractId, to, ct);
        if (requested.Except(services.Select(s => s.ServiceCode)).Any())
            throw new DomainException(PricingErrorCode.ScopeTargetInvalid, "Dịch vụ không thuộc hợp đồng trong kỳ.");

        var windows = (from service in services
                       where requested.Length == 0 || requested.Contains(service.ServiceCode, StringComparer.Ordinal)
                       from period in periods
                       let start = service.ValidFrom is { } validFrom && validFrom > period.From ? validFrom : period.From
                       where start <= period.ToInclusive
                       select new BillingPriceWindow(service.ServiceCode, start, period.ToInclusive!.Value)).ToArray();
        return await CaptureWindowsAsync(billingDocumentId, contractId, windows, requested, from, to, ct);
    }

    public async Task<IReadOnlyList<BillablePriceSnapshot>> PreviewAsync(
        Guid contractId, IReadOnlyList<BillingPriceWindow> windows, CancellationToken ct = default)
    {
        ValidateWindows(windows);
        await EnsureAddendaReadyAsync(contractId, windows.Max(w => w.To), ct);
        return await DescribeAsync(await ResolveWindowsAsync(contractId, windows, ct), ct);
    }

    public Task<IReadOnlyList<BillablePriceSnapshot>> CaptureAsync(
        Guid billingDocumentId, Guid contractId, IReadOnlyList<BillingPriceWindow> windows,
        LocalDate from, LocalDate to, CancellationToken ct = default) =>
        CaptureWindowsAsync(billingDocumentId, contractId, windows, ServiceCodes(windows), from, to, ct);

    private static string[] ServiceCodes(IReadOnlyList<BillingPriceWindow> windows) =>
        windows.Select(w => w.ServiceCode).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

    private async Task<IReadOnlyList<BillablePriceSnapshot>> CaptureWindowsAsync(
        Guid billingDocumentId, Guid contractId, IReadOnlyList<BillingPriceWindow> windows,
        string[] requested, LocalDate from, LocalDate to, CancellationToken ct)
    {
        tx.RequireTransaction();
        ValidateWindows(windows);
        if (windows.Any(w => w.From < from || w.To > to))
            throw new DomainException(PricingErrorCode.InvalidRange);

        var periods = await contracts.GetEffectivePeriodsAsync(contractId, new(from, to), ct);
        var contract = await contracts.GetSummaryAsync(contractId, ct);
        if (contract is null || windows.Any(w => !periods.Any(p => p.Contains(w.From) && p.Contains(w.To))))
            throw new DomainException(PricingErrorCode.ScopeTargetInvalid, "Khoảng tính tiền nằm ngoài hiệu lực thực tế của hợp đồng.");

        var resolvedCodes = ServiceCodes(windows);
        await EnsureAddendaReadyAsync(contractId, windows.Max(w => w.To), ct);
        var serviceMap = await catalog.ByCodesAsync(resolvedCodes, ct);
        var groups = (await catalog.GroupsAsync(ct)).ToDictionary(g => g.Code);

        var chains = new List<(string Scope, Guid? ScopeId, string ServiceType)>
        {
            ("GLOBAL", null, "*"),
        };
        foreach (var groupCode in serviceMap.Values.Select(s => s.GroupCode).Distinct())
        {
            chains.Add(("CONTRACT", contractId, groupCode));
            chains.Add(("CUSTOMER", contract.CustomerId, groupCode));
            if (groups.TryGetValue(groupCode, out var group))
                chains.Add(("SERVICE_GROUP", group.Id, groupCode));
        }

        // Acquire advisory chain locks in deterministic lexicographical order to prevent deadlocks with concurrent approvals.
        foreach (var chain in chains.OrderBy(c => $"{c.Scope}:{c.ScopeId}:{c.ServiceType}", StringComparer.Ordinal))
            await db.LockChainAsync(chain.Scope, chain.ScopeId, chain.ServiceType, ct);

        var existing = await LoadExistingUsageAsync(billingDocumentId, contractId, requested, from, to, ct);
        if (existing is not null)
        {
            if (!CoversSameWindows(existing, windows))
                throw new DomainException(PricingErrorCode.UsageConflict, "Khoảng hiệu lực đã thay đổi. Hãy tính lại bảng thanh toán.");
            return existing;
        }

        var segments = await ResolveWindowsAsync(contractId, windows, ct);
        var groupsByPriceList = segments.GroupBy(s => s.PriceListId).OrderBy(g => g.Key).ToArray();
        var priceListIds = groupsByPriceList.Select(g => g.Key).ToArray();
        await db.LockRowsAsync(priceListIds, ct);

        // Revalidate each source price list after acquiring row locks so no concurrent supersede invalidated our segments.
        foreach (var group in groupsByPriceList)
        {
            var source = await db.QuerySingleOrDefaultAsync<PriceListWindow>(
                "SELECT id, valid_from AS ValidFrom, valid_to AS ValidTo FROM pricing.price_list WHERE id = @id",
                new { id = group.Key },
                ct) ?? throw new DomainException(PricingErrorCode.NotFound, "Không tìm thấy bảng giá nguồn.");

            if (group.Any(s => s.From < source.ValidFrom || (source.ValidTo is not null && s.To > source.ValidTo)))
                throw new OptimisticLockingFailureException(typeof(PricingSnapshotService), group.Key);
        }

        await catalog.MarkReferencedAsync(resolvedCodes, "BILLING", billingDocumentId, ct);
        foreach (var group in groupsByPriceList)
            await resolver.MarkUsedAsync(group.Key, group.Max(s => s.To), ct);
        var captured = await DescribeAsync(segments, ct);

        await db.ExecuteAsync(@"
            INSERT INTO pricing.price_usage(id, contract_id, customer_id, valid_from, valid_to, requested_services)
            VALUES(@billingDocumentId, @contractId, @customerId, @from, @to, @requested)",
            new { billingDocumentId, contractId, customerId = contract.CustomerId, from, to, requested },
            ct);

        await db.ExecuteAsync(@"
            INSERT INTO pricing.price_usage_segment(id, usage_id, price_list_id, service_code, scope, valid_from, valid_to, snapshot)
            SELECT gen_random_uuid(),
                   @billingDocumentId,
                   (s->'price'->>'priceListId')::uuid,
                   s->'price'->>'serviceCode',
                   s->'price'->>'scope',
                   (s->'price'->>'from')::date,
                   (s->'price'->>'to')::date,
                   s
            FROM jsonb_array_elements(@json::jsonb) s",
            new { billingDocumentId, json = JsonSerializer.Serialize(captured, JsonConfig.Options) },
            ct);

        return captured;
    }

    private async Task<IReadOnlyList<BillablePriceSnapshot>?> LoadExistingUsageAsync(
        Guid id,
        Guid contractId,
        string[] codes,
        LocalDate from,
        LocalDate to,
        CancellationToken ct)
    {
        var row = await db.QuerySingleOrDefaultAsync<UsageRow>(@"
            SELECT contract_id AS ContractId,
                   valid_from AS ValidFrom,
                   valid_to AS ValidTo,
                   requested_services AS RequestedServices
            FROM pricing.price_usage
            WHERE id = @id",
            new { id },
            ct);

        if (row is null)
            return null;

        if (row.ContractId != contractId || row.ValidFrom != from || row.ValidTo != to || !row.RequestedServices.SequenceEqual(codes))
            throw new DomainException(PricingErrorCode.UsageConflict, "Mã chứng từ thanh toán đã được ghi nhận với hợp đồng, kỳ hoặc dịch vụ khác.");

        var json = (await db.QueryAsync<string>(
            "SELECT jsonb_agg(snapshot ORDER BY service_code, valid_from)::text FROM pricing.price_usage_segment WHERE usage_id = @id",
            new { id },
            ct)).Single();

        return JsonSerializer.Deserialize<List<BillablePriceSnapshot>>(json, JsonConfig.Options)!;
    }

    private async Task EnsureAddendaReadyAsync(Guid contractId, LocalDate through, CancellationToken ct)
    {
        var relevant = (await addenda.ForContractAsync(contractId, ct))
            .Where(a => a.EffectiveFrom <= through && a.Status is "APPROVED" or "APPLIED").ToArray();
        if (relevant.Length == 0) return;

        var ids = relevant.Select(a => a.Id).ToArray();
        var ready = (await db.QueryAsync<Guid>(
            "SELECT addendum_id FROM pricing.addendum_application WHERE addendum_id = ANY(@ids) AND status = 'APPLIED'",
            new { ids }, ct)).ToHashSet();
        var pending = relevant.Where(a => a.Status != "APPLIED" || !ready.Contains(a.Id)).ToArray();
        if (pending.Length > 0)
            throw new DomainException(PricingErrorCode.AddendumNotReady,
                $"Chưa đồng bộ giá từ phụ lục {string.Join(", ", pending.Select(a => a.Number))}.",
                new Dictionary<string, object?> { ["addendumIds"] = pending.Select(a => a.Id).ToArray() });
    }

    private static void ValidateWindows(IReadOnlyList<BillingPriceWindow> windows)
    {
        if (windows.Count == 0 || windows.Any(w => string.IsNullOrWhiteSpace(w.ServiceCode) || w.From > w.To))
            throw new DomainException(PricingErrorCode.InvalidRange);
        foreach (var service in windows.GroupBy(w => w.ServiceCode))
        {
            LocalDate? previousEnd = null;
            foreach (var window in service.OrderBy(w => w.From))
            {
                if (window.From <= previousEnd) throw new DomainException(PricingErrorCode.InvalidRange);
                previousEnd = window.To;
            }
        }
    }

    private async Task<List<PriceSegment>> ResolveWindowsAsync(
        Guid contractId, IReadOnlyList<BillingPriceWindow> windows, CancellationToken ct)
    {
        var segments = new List<PriceSegment>();
        foreach (var window in windows.GroupBy(w => (w.From, w.To)).OrderBy(g => g.Key.From))
        {
            var resolution = await resolver.ResolveAsync(contractId, window.Select(w => w.ServiceCode).ToArray(),
                window.Key.From, window.Key.To, ct);
            if (resolution.Gaps.Count > 0)
                throw new DomainException(PricingErrorCode.NoPrice,
                    "Thiếu đơn giá cho dịch vụ trong khoảng hợp đồng có hiệu lực.",
                    new Dictionary<string, object?> { ["gaps"] = resolution.Gaps });
            segments.AddRange(resolution.Segments);
        }
        return segments;
    }

    private async Task<IReadOnlyList<BillablePriceSnapshot>> DescribeAsync(
        IReadOnlyList<PriceSegment> segments, CancellationToken ct)
    {
        var services = await catalog.ByCodesAsync(segments.Select(s => s.ServiceCode).Distinct().ToArray(), ct);
        return segments.Select(s => new BillablePriceSnapshot(s, services[s.ServiceCode].Name,
            services[s.ServiceCode].DefaultTaxRate)).ToArray();
    }

    private static bool CoversSameWindows(IReadOnlyList<BillablePriceSnapshot> existing, IReadOnlyList<BillingPriceWindow> windows)
    {
        var segments = existing.Select(x => x.Price).ToArray();
        if (segments.Any(s => !windows.Any(w => s.ServiceCode == w.ServiceCode && s.From >= w.From && s.To <= w.To)))
            return false;
        foreach (var w in windows)
        {
            var from = w.From;
            var matches = segments.Where(s => s.ServiceCode == w.ServiceCode && s.From >= w.From && s.To <= w.To)
                .OrderBy(s => s.From).ToArray();
            foreach (var segment in matches)
            {
                if (segment.From != from) return false;
                from = segment.To.PlusDays(1);
            }
            if (from != w.To.PlusDays(1)) return false;
        }
        return true;
    }
}
