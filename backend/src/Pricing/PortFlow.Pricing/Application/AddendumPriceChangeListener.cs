using NodaTime;

using PortFlow.Contract.Api;
using PortFlow.Pricing.Api;
using PortFlow.Pricing.Domain;
using PortFlow.Pricing.Infrastructure;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Events;
using PortFlow.Shared.Messaging;
using PortFlow.Shared.Persistence;

namespace PortFlow.Pricing.Application;

/// <summary>
/// Consumes <see cref="AddendumEffective"/> idempotently, creates contract-scoped price list versions
/// inside a SQL savepoint (all-or-nothing across service groups), and records <c>NEEDS_ADJUSTMENT</c> on conflict.
/// </summary>
public sealed class AddendumPriceChangeListener(
    PricingStore db,
    DbSession session,
    ITransactionRunner tx,
    IInboxGuard inbox,
    IContractQuery contracts,
    IPriceAddendumQuery addenda,
    IServiceCatalogQuery catalog,
    IPricingResolver resolver,
    PriceListService pricing,
    PricingApproval approval,
    PricingNotifications notifications) : IDomainEventListener<AddendumEffective>
{
    private sealed record ChainRow(
        Guid Id,
        string Currency,
        string Status,
        int ListVersion,
        LocalDate ValidFrom,
        LocalDate? ValidTo,
        LocalDate? BilledThrough);

    private sealed record ExistingLineRow(
        string ServiceCode,
        decimal UnitPrice,
        string Uom,
        decimal MinQty,
        string? Note);

    public Task HandleAsync(AddendumEffective e, CancellationToken cancellationToken) =>
        tx.ExecuteAsync(async ct =>
        {
            if (!await inbox.FirstSeenAsync(e.Metadata.EventId.ToString(), "pricing.addendum", ct))
                return;

            var claimed = await db.ExecuteAsync(@"
                INSERT INTO pricing.addendum_application(addendum_id, event_id, contract_id, status)
                VALUES(@AddendumId, @eventId, @ContractId, 'APPLIED')
                ON CONFLICT DO NOTHING",
                new { e.AddendumId, e.ContractId, eventId = e.Metadata.EventId },
                ct);
            if (claimed == 0)
                return;

            try
            {
                var ids = await session.InSavepointAsync(token => ApplyAsync(e, token), ct);
                await db.ExecuteAsync(
                    "UPDATE pricing.addendum_application SET price_list_ids = @ids WHERE addendum_id = @AddendumId",
                    new { ids = ids.ToArray(), e.AddendumId },
                    ct);
            }
            catch (DomainException error)
            {
                // Keep the event acknowledged while recording the issue for manual adjustment/retry.
                await db.ExecuteAsync(@"
                    UPDATE pricing.addendum_application
                    SET status = 'NEEDS_ADJUSTMENT',
                        error_code = @code,
                        detail = @detail
                    WHERE addendum_id = @AddendumId",
                    new { e.AddendumId, code = error.Code.Code, detail = error.Message },
                    ct);

                await notifications.AddendumIssueAsync(e, error.Code.Code, error.Message, ct);
            }
        }, cancellationToken);

    private async Task<List<Guid>> ApplyAsync(AddendumEffective e, CancellationToken ct)
    {
        var source = await addenda.FindAsync(e.AddendumId, ct);
        var summary = await contracts.GetSummaryAsync(e.ContractId, ct);
        var terms = await contracts.GetTermsAtAsync(e.ContractId, e.EffectiveFrom, ct);
        var effectiveServices = await contracts.GetServicesAtAsync(e.ContractId, e.EffectiveFrom, ct);
        // Current status does not invalidate an already applied historical addendum.
        var contract = summary is null || terms is null ? null : new ContractTarget
        {
            Id = summary.Id, Number = summary.Number, OwnerDepartmentId = summary.OwnerDepartmentId,
            EffectiveFrom = summary.EffectiveFrom, EffectiveTo = terms.EffectiveTo,
            Services = effectiveServices.Select(s => new ContractService(s.ServiceCode, s.Mandatory)).ToList()
        };

        if (source is null
            || source.Status != "APPLIED"
            || source.ContractId != e.ContractId
            || source.EffectiveFrom != e.EffectiveFrom
            || contract is null
            || e.EffectiveFrom < contract.EffectiveFrom
            || e.EffectiveFrom > contract.EffectiveTo)
        {
            throw new DomainException(PricingErrorCode.ScopeTargetInvalid, "Nguồn phụ lục hoặc hợp đồng không hợp lệ.");
        }

        if (e.PriceChanges.Count == 0
            || e.PriceChanges.Select(l => l.ServiceCode).Distinct(StringComparer.Ordinal).Count() != e.PriceChanges.Count)
        {
            throw new DomainException(PricingErrorCode.DuplicateLine, "Phụ lục phải có dịch vụ và không trùng dòng.");
        }

        if (!e.PriceChanges.OrderBy(l => l.ServiceCode).SequenceEqual(source.Lines.OrderBy(l => l.ServiceCode)))
            throw new DomainException(PricingErrorCode.ScopeTargetInvalid, "Sự kiện không khớp nội dung phụ lục đã duyệt.");

        // Delivery can be out of order. A later change must wait for earlier applied sources.
        var earlier = (await addenda.ForContractAsync(e.ContractId, ct))
            .Where(a => a.Id != e.AddendumId && a.Status == "APPLIED" && a.EffectiveFrom < e.EffectiveFrom).ToList();
        if (earlier.Count > 0)
        {
            var completed = await db.QueryAsync<Guid>(
                "SELECT addendum_id FROM pricing.addendum_application WHERE addendum_id=ANY(@ids) AND status='APPLIED'",
                new { ids = earlier.Select(a => a.Id).ToArray() }, ct);
            if (completed.Count != earlier.Count)
                throw new InvalidOperationException("Earlier price addenda are not ready; retry after they are applied in Pricing.");
        }

        var services = await catalog.ByCodesAsync(e.PriceChanges.Select(l => l.ServiceCode).ToArray(), ct);
        foreach (var line in e.PriceChanges)
        {
            if (!services.TryGetValue(line.ServiceCode, out var svc) || !svc.Active)
                throw new DomainException(PricingErrorCode.ServiceInactive, "Phụ lục dùng dịch vụ không tồn tại hoặc đã ngưng sử dụng.");
            if (!contract.Services.Any(s => s.ServiceCode == line.ServiceCode))
                throw new DomainException(PricingErrorCode.ScopeTargetInvalid, "Dịch vụ đổi giá chưa thuộc hợp đồng.");
            if (line.UnitPrice < 0 || decimal.Round(line.UnitPrice, 2) != line.UnitPrice || line.UnitPrice > 9999999999999999.99m)
                throw new DomainException(SysErrorCode.SYS_VALIDATION, "Đơn giá phụ lục không hợp lệ.");
        }

        var groups = e.PriceChanges
            .GroupBy(l => services[l.ServiceCode].GroupCode)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .ToList();

        foreach (var group in groups)
            await db.LockChainAsync("CONTRACT", e.ContractId, group.Key, ct);

        var currentIds = await db.QueryAsync<Guid>(@"
            SELECT id
            FROM pricing.price_list
            WHERE scope = 'CONTRACT'
              AND scope_id = @ContractId
              AND service_type = ANY(@groups)",
            new { e.ContractId, groups = groups.Select(g => g.Key).ToArray() },
            ct);
        if (currentIds.Count > 0)
            await db.LockRowsAsync(currentIds, ct);

        var createdIds = new List<Guid>(groups.Count);
        foreach (var group in groups)
        {
            var chain = await db.QueryAsync<ChainRow>(@"
                SELECT id, currency, status, list_version AS ListVersion,
                       valid_from AS ValidFrom, valid_to AS ValidTo, billed_through AS BilledThrough
                FROM pricing.price_list
                WHERE scope = 'CONTRACT'
                  AND scope_id = @ContractId
                  AND service_type = @type
                ORDER BY list_version DESC",
                new { e.ContractId, type = group.Key },
                ct);

            if (chain.Any(p => p.Status is "DRAFT" or "SUBMITTED"))
                throw new DomainException(PricingErrorCode.VersionConflict, "Đang có phiên bản giá hợp đồng chưa duyệt.");

            var previous = chain.FirstOrDefault(p => p.Status is "APPROVED" or "EFFECTIVE" or "EXPIRED");
            var currency = group.First().Currency;
            if (currency is not ("VND" or "USD")
                || group.Any(l => l.Currency != currency)
                || (previous is not null && previous.Currency != currency))
            {
                throw new DomainException(PricingErrorCode.ScopeInvalid, "Tiền tệ phụ lục phải thống nhất với bảng giá hợp đồng.");
            }

            List<LineInput> lines;
            if (previous is not null)
            {
                PricingApproval.ValidateNewVersionDates(previous.ValidFrom, previous.ValidTo, previous.BilledThrough, e.EffectiveFrom);
                var prevLines = await db.QueryAsync<ExistingLineRow>(@"
                    SELECT service_code AS ServiceCode, unit_price AS UnitPrice, uom, min_qty AS MinQty, note
                    FROM pricing.price_list_line
                    WHERE price_list_id = @id
                    ORDER BY service_code",
                    new { id = previous.Id },
                    ct);
                lines = prevLines.Select(l => new LineInput(l.ServiceCode, l.UnitPrice, l.Uom, l.MinQty, l.Note)).ToList();
            }
            else
            {
                var allServices = await catalog.ByCodesAsync(contract.Services.Select(s => s.ServiceCode).ToArray(), ct);
                var unchanged = allServices.Values.Where(s => s.GroupCode == group.Key && !group.Any(l => l.ServiceCode == s.Code)).ToList();
                var baseline = unchanged.Count == 0 ? new Resolution([], []) : await resolver.ResolveAsync(
                    e.ContractId,
                    unchanged.Select(s => s.Code).ToArray(),
                    e.EffectiveFrom,
                    e.EffectiveFrom,
                    ct);
                if (baseline.Gaps.Count > 0 || baseline.Segments.Any(seg => seg.Currency != currency))
                    throw new DomainException(PricingErrorCode.NoPrice, "Unchanged contract services need a complete baseline in the addendum currency.");
                lines = baseline.Segments
                    .Where(seg => seg.Currency == currency)
                    .Select(seg => new LineInput(seg.ServiceCode, seg.UnitPrice, seg.Uom, seg.MinQty, null))
                    .ToList();
            }

            foreach (var change in group)
            {
                var idx = lines.FindIndex(l => l.ServiceCode == change.ServiceCode);
                if (idx >= 0)
                    lines[idx] = lines[idx] with { UnitPrice = change.UnitPrice };
                else
                    lines.Add(new LineInput(change.ServiceCode, change.UnitPrice, services[change.ServiceCode].Uom, 0m, null));
            }

            var nextVersion = chain.Select(p => p.ListVersion).DefaultIfEmpty(0).Max() + 1;
            var id = await pricing.InsertFromAddendumAsync(
                e.ContractId,
                group.Key,
                $"Giá {contract.Number} – {source.Number}",
                currency,
                e.EffectiveFrom,
                previous?.ValidTo ?? contract.EffectiveTo,
                $"Phụ lục {source.Number}; approvedVia=ADDENDUM",
                nextVersion,
                previous?.Id,
                e.AddendumId,
                contract.OwnerDepartmentId,
                lines,
                ct);

            await approval.ApproveFromAddendumAsync(id, ct);
            createdIds.Add(id);
        }

        return createdIds;
    }
}

// Distinct listener ID preserves durable legacy publications without changing Shared dispatch semantics.
public sealed class ContractAddendumPriceChangeListener(AddendumPriceChangeListener legacy)
    : IDomainEventListener<PortFlow.Contract.Api.Events.AddendumEffective>
{
    public Task HandleAsync(PortFlow.Contract.Api.Events.AddendumEffective e, CancellationToken ct) =>
        e.Type != "PRICE_CHANGE" ? Task.CompletedTask : legacy.HandleAsync(new AddendumEffective(e.Metadata,
            e.AddendumId, e.ContractId, e.EffectiveFrom,
            e.PriceChanges.Select(l => new AddendumPriceChange(l.ServiceCode, l.UnitPrice, l.Currency)).ToList()), ct);
}
