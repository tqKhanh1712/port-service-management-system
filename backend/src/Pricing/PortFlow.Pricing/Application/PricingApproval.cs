using System.Text.Json;
using Microsoft.Extensions.Logging;
using NodaTime;

using PortFlow.Contract.Api;
using PortFlow.Customer.Api;
using PortFlow.Shared.Audit;
using PortFlow.Pricing.Api;
using PortFlow.Pricing.Domain;
using PortFlow.Pricing.Infrastructure;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Events;
using PortFlow.Shared.Outbox;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Scheduling;
using PortFlow.Shared.Security;
using PortFlow.Shared.Time;
using PortFlow.Workflow.Api;

namespace PortFlow.Pricing.Application;

/// <summary>
/// Handles PRICE_LIST workflow callbacks inside the same DbSession transaction as WorkflowEngine.
/// Separated from <see cref="PriceListService"/> to avoid a circular dependency with <see cref="IWorkflowService"/>.
/// </summary>
public sealed class PricingApproval(
    PricingStore db,
    ITransactionRunner tx,
    IBusinessClock clock,
    ICurrentUserProvider users,
    DomainEventPublisher events,
    EventMetadataFactory metadata,
    PricingOptions options,
    PriceListExpiryRecipients expiryRecipients,
    IEnumerable<DomainEventListenerRegistration> listeners,
    IAuditAppender audit,
    ICustomerQuery customers,
    IContractQuery contracts) : IApprovableDocumentHandler, IPriceListLifecycleApi
{
    public string DocumentType => "PRICE_LIST";

    internal sealed record HeaderRow(
        Guid Id,
        string Code,
        string Scope,
        Guid? ScopeId,
        string ServiceType,
        string Name,
        int ListVersion,
        int RevisionNumber,
        string Currency,
        string Status,
        LocalDate ValidFrom,
        LocalDate? ValidTo,
        bool UsedInBilling,
        LocalDate? BilledThrough,
        Guid? PreviousVersionId,
        Guid? SupersededById,
        Guid? SourceAddendumId);

    public Task OnStepStartedAsync(Guid documentId, int stepOrder, CancellationToken ct) =>
        Task.CompletedTask;

    public async Task<DocumentSummary> SummarizeAsync(Guid documentId, CancellationToken ct)
    {
        var p = await LoadHeaderAsync(documentId, locked: false, ct);
        var total = await db.QuerySingleOrDefaultAsync<decimal?>(
            "SELECT coalesce(sum(unit_price), 0) FROM pricing.price_list_line WHERE price_list_id = @id",
            new { id = documentId },
            ct) ?? 0m;
        string? customerName = null;
        if (p.Scope == "CUSTOMER" && p.ScopeId is { } customerId)
        {
            customerName = (await customers.GetSummaryAsync(customerId, ct))?.Name;
        }
        else if (p.Scope == "CONTRACT" && p.ScopeId is { } contractId)
        {
            var contract = await contracts.FindAsync(contractId, ct);
            customerName = contract?.CustomerName;
            if (string.IsNullOrWhiteSpace(customerName) && contract is not null)
                customerName = (await customers.GetSummaryAsync(contract.CustomerId, ct))?.Name;
        }
        return new DocumentSummary(p.Code, p.Name, customerName, total, p.Currency);
    }

    public Task OnApprovedAsync(Guid documentId, ApprovalOutcome outcome, CancellationToken ct) =>
        tx.ExecuteAsync(async token =>
        {
            var p = await LockAndLoadAsync(documentId, token);
            if (p.Status != "SUBMITTED")
                throw new DomainException(PricingErrorCode.InvalidTransition, "Bảng giá chưa ở trạng thái chờ duyệt (SUBMITTED).");
            await ApproveInternalAsync(p, token);
        }, ct);

    internal Task ApproveFromAddendumAsync(Guid id, CancellationToken ct) =>
        tx.ExecuteAsync(async token =>
        {
            var p = await LockAndLoadAsync(id, token);
            if (p.Status != "DRAFT" || p.SourceAddendumId is null)
                throw new DomainException(PricingErrorCode.InvalidTransition, "Chỉ bản nháp sinh từ phụ lục đã duyệt được áp dụng trực tiếp.");
            await ApproveInternalAsync(p, token);
        }, ct);

    public Task OnRejectedAsync(Guid documentId, string? comment, CancellationToken ct) =>
        ReturnToSubmitterAsync(documentId, "REJECTED", comment, ct);

    public Task OnRevisionRequestedAsync(Guid documentId, string? comment, CancellationToken ct) =>
        ReturnToSubmitterAsync(documentId, "DRAFT", comment, ct);

    public Task RunLifecycleAsync(CancellationToken ct = default) =>
        tx.ExecuteAsync(async token =>
        {
            var today = clock.Today();
            var ids = await db.QueryAsync<Guid>(@"
                SELECT id
                FROM pricing.price_list
                WHERE (status = 'APPROVED' AND valid_from <= @today)
                   OR (status = 'EFFECTIVE' AND valid_to < @today)
                ORDER BY valid_from, id",
                new { today },
                token);

            foreach (var id in ids)
            {
                var p = await LockAndLoadAsync(id, token);
                if (p.Status == "APPROVED" && p.ValidFrom <= today)
                {
                    if (p.PreviousVersionId is { } prevId)
                    {
                        var previous = await LoadHeaderAsync(prevId, locked: true, token);
                        if (previous.Status == "EFFECTIVE")
                            await TransitionStateAsync(previous, "SUPERSEDED", token);
                    }

                    var effective = await TransitionStateAsync(p, "EFFECTIVE", token);
                    if (effective.ValidTo is { } end && end < today)
                        await TransitionStateAsync(effective, effective.SupersededById is null ? "EXPIRED" : "SUPERSEDED", token);
                }
                else if (p.Status == "EFFECTIVE" && p.ValidTo is { } end && end < today)
                {
                    await TransitionStateAsync(p, p.SupersededById is null ? "EXPIRED" : "SUPERSEDED", token);
                }
            }
        }, ct);

    private Task ReturnToSubmitterAsync(Guid documentId, string targetStatus, string? comment, CancellationToken ct) =>
        tx.ExecuteAsync(async token =>
        {
            var p = await LockAndLoadAsync(documentId, token);
            if (p.Status != "SUBMITTED")
                throw new DomainException(PricingErrorCode.InvalidTransition, "Bảng giá chưa ở trạng thái chờ duyệt (SUBMITTED).");
            await TransitionStateAsync(p, targetStatus, token, comment);
        }, ct);

    internal async Task ApproveInternalAsync(HeaderRow p, CancellationToken token)
    {
        var today = clock.Today();

        var serviceCodes = (await db.QueryAsync<string>(
            "SELECT service_code FROM pricing.price_list_line WHERE price_list_id = @id",
            new { id = p.Id },
            token)).ToArray();

        if (serviceCodes.Length > 0)
        {
            var billed = (await db.QueryAsync<bool>(@"
                SELECT EXISTS(
                    SELECT 1
                    FROM pricing.price_usage u
                    JOIN pricing.price_usage_segment s ON s.usage_id = u.id
                    WHERE s.service_code = ANY(@codes)
                      AND s.valid_to >= @ValidFrom
                      AND (@ValidTo::date IS NULL OR s.valid_from <= @ValidTo)
                      AND (
                            @Scope = 'GLOBAL'
                         OR @Scope = 'SERVICE_GROUP'
                         OR (@Scope = 'CONTRACT' AND u.contract_id = @ScopeId)
                         OR (@Scope = 'CUSTOMER' AND u.customer_id = @ScopeId)
                      )
                      AND array_position(@priority::text[], s.scope) >= array_position(@priority::text[], @Scope)
                )",
                new
                {
                    p.Scope,
                    p.ScopeId,
                    p.ValidFrom,
                    p.ValidTo,
                    codes = serviceCodes,
                    priority = options.Priority.ToArray(),
                },
                token)).Single();

            if (billed)
                throw new DomainException(PricingErrorCode.RetroactiveBilled, "Khoảng giá này đã được dùng lập bảng thanh toán; cần hồ sơ điều chỉnh.");
        }

        if (p.PreviousVersionId is { } previousId)
        {
            var previous = await LoadHeaderAsync(previousId, locked: true, token);
            if (previous.Status is not ("APPROVED" or "EFFECTIVE") && !(p.SourceAddendumId is not null && previous.Status == "EXPIRED"))
                throw new DomainException(PricingErrorCode.VersionNotLatest, "Phiên bản trước không còn cho phép thay thế.");

            ValidateNewVersionDates(previous.ValidFrom, previous.ValidTo, previous.BilledThrough, p.ValidFrom);
            if (p.Currency != previous.Currency)
                throw new DomainException(PricingErrorCode.ScopeInvalid, "Không thể đổi tiền tệ giữa các phiên bản.");

            var shortenedTo = p.ValidFrom.PlusDays(-1);
            if (p.ValidFrom <= today && previous.Status != "EXPIRED")
            {
                if (previous.Status == "APPROVED")
                    await UpdateParentAndStateAsync(previous, shortenedTo, p.Id, "EFFECTIVE", token);
                await UpdateParentAndStateAsync(previous with { ValidTo = shortenedTo, SupersededById = p.Id, Status = previous.Status == "APPROVED" ? "EFFECTIVE" : previous.Status },
                    shortenedTo, p.Id, "SUPERSEDED", token);
            }
            else
            {
                var currentUser = users.Current();
                var actor = currentUser.Id;
                var actorName = string.IsNullOrWhiteSpace(currentUser.FullName) ? "Hệ thống" : currentUser.FullName;
                var before = await db.SnapshotAsync(previous.Id, token);
                await db.ExecuteAsync(@"
                    UPDATE pricing.price_list
                    SET valid_to = @shortenedTo,
                        superseded_by_id = @supersededById,
                        version = version + 1,
                        updated_at = now(),
                        updated_by = @actor
                    WHERE id = @id",
                    new { id = previous.Id, shortenedTo, supersededById = p.Id, actor },
                    token);
                await db.RecordAuditAsync(previous.Id, actor, "VALIDITY_SHORTENED", token, beforeSnapshot: before);
                await audit.AppendAsync(new(AuditKind.BUSINESS, actor == Guid.Empty ? null : actor, actorName,
                    "PRICE_LIST", previous.Id, "PRICE_LIST", previous.Id, "PRICE_LIST_VALIDITY_SHORTENED",
                    FromStatus: previous.Status, ToStatus: previous.Status,
                    Before: SnapshotObject(before), After: SnapshotObject(await db.SnapshotAsync(previous.Id, token)),
                    Payload: new { supersededById = p.Id, validTo = shortenedTo }), token);
            }
        }

        var nextStatus = p.ValidFrom > today ? "APPROVED" : "EFFECTIVE";
        var updated = await TransitionStateAsync(p, nextStatus, token);
        if (updated.Status == "EFFECTIVE" && updated.ValidTo is { } validTo && validTo < today)
            await TransitionStateAsync(updated, "EXPIRED", token);

        // Enforce deferred exclusion constraint immediately inside this transaction so any overlap rolls back the workflow step.
        await db.ExecuteAsync("SET CONSTRAINTS pricing.ex_pl_overlap IMMEDIATE", ct: token);
    }

    public static void ValidateNewVersionDates(LocalDate from, LocalDate? to, LocalDate? billedThrough, LocalDate nextFrom)
    {
        if (nextFrom <= from || (to is not null && nextFrom > to))
            throw new DomainException(PricingErrorCode.NewVersionDateInvalid, "Ngày bắt đầu phiên bản mới phải sau ngày bắt đầu và nằm trong kỳ của bản trước.");
        if (billedThrough is not null && nextFrom <= billedThrough)
            throw new DomainException(PricingErrorCode.RetroactiveBilled, "Không được thay đổi giá trong kỳ đã lập bảng thanh toán.");
    }

    private async Task<HeaderRow> LockAndLoadAsync(Guid id, CancellationToken ct)
    {
        var initial = await LoadHeaderAsync(id, locked: false, ct);
        await db.LockChainAsync(initial.Scope, initial.ScopeId, initial.ServiceType, ct);
        await db.LockRowsAsync(initial.PreviousVersionId is { } prev ? [id, prev] : [id], ct);
        return await LoadHeaderAsync(id, locked: true, ct);
    }

    private async Task<HeaderRow> LoadHeaderAsync(Guid id, bool locked, CancellationToken ct)
    {
        var sql = @"
            SELECT id, code, scope, scope_id AS ScopeId, service_type AS ServiceType, name,
                   list_version AS ListVersion, revision_number AS RevisionNumber, currency, status,
                   valid_from AS ValidFrom, valid_to AS ValidTo, used_in_billing AS UsedInBilling,
                   billed_through AS BilledThrough, previous_version_id AS PreviousVersionId,
                   superseded_by_id AS SupersededById, source_addendum_id AS SourceAddendumId
            FROM pricing.price_list
            WHERE id = @id" + (locked ? " FOR UPDATE" : "");

        return await db.QuerySingleOrDefaultAsync<HeaderRow>(sql, new { id }, ct)
            ?? throw new DomainException(PricingErrorCode.NotFound, "Không tìm thấy bảng giá.");
    }

    private async Task UpdateParentAndStateAsync(
        HeaderRow row,
        LocalDate validTo,
        Guid supersededById,
        string targetStatus,
        CancellationToken ct)
    {
        PriceListTransitions.Ensure(row.Status, targetStatus, row.SourceAddendumId is not null);
        var before = await db.SnapshotAsync(row.Id, ct);
        await db.ExecuteAsync(@"
            UPDATE pricing.price_list
            SET valid_to = @validTo,
                superseded_by_id = @supersededById,
                status = @targetStatus,
                version = version + 1,
                updated_at = now(),
                updated_by = @actor
            WHERE id = @id",
            new { id = row.Id, validTo, supersededById, targetStatus, actor = users.Current().Id },
            ct);
        await db.RecordAuditAsync(row.Id, users.Current().Id, targetStatus, ct, beforeSnapshot: before);
        await PublishStateEventAsync(row with { ValidTo = validTo, SupersededById = supersededById, Status = targetStatus }, targetStatus, null, ct);
    }

    private async Task<HeaderRow> TransitionStateAsync(
        HeaderRow row,
        string targetStatus,
        CancellationToken ct,
        string? comment = null)
    {
        PriceListTransitions.Ensure(row.Status, targetStatus, row.SourceAddendumId is not null);
        if (row.SourceAddendumId is { } addendum)
            comment ??= $"approvedVia=ADDENDUM; sourceAddendumId={addendum}";

        var before = await db.SnapshotAsync(row.Id, ct);
        await db.ExecuteAsync(@"
            UPDATE pricing.price_list
            SET status = @targetStatus,
                version = version + 1,
                updated_at = now(),
                updated_by = @actor
            WHERE id = @id",
            new { id = row.Id, targetStatus, actor = users.Current().Id },
            ct);

        var auditAction = targetStatus == "DRAFT" ? "REVISION_REQUESTED" : targetStatus;
        var currentUser = users.Current();
        var actor = currentUser.Id;
        var actorName = string.IsNullOrWhiteSpace(currentUser.FullName) ? "Hệ thống" : currentUser.FullName;
        await db.RecordAuditAsync(row.Id, actor, auditAction, ct, comment, before);
        if (targetStatus == "APPROVED" && row.SourceAddendumId is not null)
        {
            await audit.AppendAsync(new(AuditKind.BUSINESS, actor == Guid.Empty ? null : actor, actorName,
                "PRICE_LIST", row.Id, "PRICE_LIST", row.Id, "PRICE_LIST_APPROVED_FROM_ADDENDUM",
                FromStatus: row.Status, ToStatus: "APPROVED", Note: comment,
                Payload: new { row.Code, row.ListVersion, row.ValidFrom, row.ValidTo, row.SourceAddendumId }), ct);
        }
        var updated = row with { Status = targetStatus };
        await PublishStateEventAsync(updated, targetStatus, comment, ct);
        return updated;
    }

    private static JsonElement SnapshotObject(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private async Task PublishStateEventAsync(HeaderRow p, string status, string? comment, CancellationToken ct)
    {
        IDomainEvent? evt = status switch
        {
            "EFFECTIVE" => new PriceListEffective(
                metadata.Create(), p.Id, p.Code, p.Scope, p.ScopeId, p.ServiceType, p.ListVersion, p.ValidFrom, p.ValidTo, p.PreviousVersionId),
            "SUPERSEDED" when p.SupersededById is { } next && p.ValidTo is { } end =>
                new PriceListSuperseded(metadata.Create(), p.Id, next, end),
            "EXPIRED" when p.ValidTo is { } end =>
                new PriceListExpired(metadata.Create(), p.Id, end),
            "REJECTED" =>
                new PriceListRejected(metadata.Create(), p.Id, comment),
            _ => null,
        };

        if (evt is not null)
            await events.PublishAsync(evt, ct);
    }

    private sealed record ExpiringRow(
        Guid Id,
        string Code,
        Guid? ScopeId,
        string Status,
        LocalDate? ValidTo,
        Guid? CreatedBy,
        Guid? OwnerDepartmentId);

    public static int? ResolveReminderThreshold(int daysLeft) => daysLeft switch
    {
        <= 0 => null,
        <= 7 => 7,
        <= 15 => 15,
        <= 30 => 30,
        _ => null,
    };

    public Task<bool> PublishExpiringSoonAsync(Guid priceListId, CancellationToken ct = default) =>
        tx.ExecuteAsync(async token =>
        {
            var row = await db.QuerySingleOrDefaultAsync<ExpiringRow>(@"
                SELECT id AS Id,
                       code AS Code,
                       scope_id AS ScopeId,
                       status AS Status,
                       valid_to AS ValidTo,
                       created_by AS CreatedBy,
                       owner_department_id AS OwnerDepartmentId
                FROM pricing.price_list
                WHERE id = @priceListId
                FOR UPDATE",
                new { priceListId },
                token);

            if (row is null || row.Status != "EFFECTIVE" || row.ValidTo is not { } validTo)
                return false;

            var daysLeft = Period.Between(clock.Today(), validTo, PeriodUnits.Days).Days;
            if (ResolveReminderThreshold(daysLeft) is not { } threshold)
                return false;

            var meta = metadata.Create();
            var inserted = await db.QuerySingleOrDefaultAsync<int?>(@"
                INSERT INTO pricing.expiry_notice (price_list_id, valid_to, days_before, event_id)
                VALUES (@priceListId, @validTo, @threshold, @eventId)
                ON CONFLICT (price_list_id, valid_to, days_before) DO NOTHING
                RETURNING 1",
                new { priceListId = row.Id, validTo, threshold, eventId = meta.EventId },
                token);

            if (inserted is null)
                return false;

            var recipients = await expiryRecipients.ResolveAsync(row.CreatedBy, row.OwnerDepartmentId, token);
            if (recipients.Count > 0 &&
                !listeners.Any(listener => listener.EventType.IsAssignableFrom(typeof(PriceListExpiryNotificationRequested))))
                throw new InvalidOperationException("Price-list expiry requires a registered notification listener.");

            await events.PublishAsync(
                new PriceListExpiringSoon(meta, row.Id, row.Code, row.ScopeId, validTo, daysLeft, row.CreatedBy),
                token);
            if (recipients.Count > 0)
                await events.PublishAsync(
                    new PriceListExpiryNotificationRequested(meta, row.Id, row.Code, validTo, daysLeft, threshold, recipients),
                    token);

            return true;
        }, ct);
}

public sealed class PriceListLifecycleJob(PricingApproval approval) : IScheduledJob
{
    public string Name => "pricing-lifecycle";

    public JobSchedule Schedule => JobSchedule.WithFixedDelay(TimeSpan.FromMinutes(1));

    public TimeSpan? InitialDelay => TimeSpan.FromSeconds(5);

    public Task RunAsync(CancellationToken cancellationToken) =>
        approval.RunLifecycleAsync(cancellationToken);
}

public sealed class PriceListExpiryReminderJob(
    IPriceListReadApi readApi,
    IPriceListLifecycleApi lifecycleApi,
    IBusinessClock clock,
    PricingOptions options,
    ILogger<PriceListExpiryReminderJob> logger) : IScheduledJob
{
    public string Name => "pricing-expiry-reminder";

    public JobSchedule Schedule { get; } =
        JobSchedule.ByCron("0 0 8 * * *", TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh"));

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        if (!options.EnableBuiltInExpiryReminderJob)
            return;

        var today = clock.Today();
        var maxDate = today.PlusDays(30);
        ExpiringPriceListCursor? cursor = null;

        while (true)
        {
            var page = await readApi.GetExpiringPriceListsAsync(today, maxDate, cursor, 100, cancellationToken);
            foreach (var item in page.Items)
            {
                try
                {
                    await lifecycleApi.PublishExpiringSoonAsync(item.Id, cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Failed to publish expiry reminder for price list {PriceListId}", item.Id);
                }
            }

            if (!page.HasMore || page.NextCursor is null)
                break;

            cursor = page.NextCursor;
        }
    }
}
