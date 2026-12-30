using System.Text.Json;

using NodaTime;

using PortFlow.Contract.Api;
using PortFlow.Customer.Api;
using PortFlow.Shared.Audit;
using PortFlow.Identity.Api;
using PortFlow.Pricing.Api;
using PortFlow.Pricing.Domain;
using PortFlow.Pricing.Infrastructure;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Events;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Security;
using PortFlow.Shared.Time;
using PortFlow.Shared.Web;
using PortFlow.Workflow.Api;

namespace PortFlow.Pricing.Application;

public sealed class PriceListService(
    PricingStore db,
    IServiceCatalogQuery catalog,
    IContractQuery contracts,
    ICustomerQuery customers,
    IDataScopeQuery scopes,
    IWorkflowService workflow,
    ITransactionRunner tx,
    ICurrentUserProvider users,
    DomainEventPublisher events,
    EventMetadataFactory metadata,
    IBusinessClock clock,
    IAuditAppender audit) : IPriceListReadApi
{
    private static readonly HashSet<string> ValidScopes = ["CONTRACT", "CUSTOMER", "SERVICE_GROUP", "GLOBAL"];
    private static readonly HashSet<string> ValidCurrencies = ["VND", "USD"];
    private static readonly HashSet<string> StandardScopes = ["GLOBAL", "SERVICE_GROUP"];
    private static readonly HashSet<string> PublishedStatuses = ["APPROVED", "EFFECTIVE", "SUPERSEDED", "EXPIRED"];
    private static readonly HashSet<string> OpenContractStatuses =
        ["DRAFT", "SUBMITTED", "UNDER_REVIEW", "REVISION_REQUESTED", "APPROVED", "ACTIVE"];

    private sealed record PriceListHeaderRow(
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
        Guid? SourceAddendumId,
        Guid? WorkflowInstanceId,
        Guid? OwnerDepartmentId,
        Guid? CreatedBy,
        string? Note,
        long Version,
        Instant CreatedAt,
        Instant? UpdatedAt);

    private sealed record AuditHistoryRow(
        Guid Id,
        Instant At,
        string ActorName,
        string Action,
        string? Comment,
        string Snapshot,
        string? BeforeSnapshot);

    public async Task<PageResponse<PriceListRow>> ListAsync(
        string? scope,
        Guid? scopeId,
        string? serviceType,
        string? status,
        LocalDate? validAt,
        bool latestOnly,
        int page,
        int size,
        CancellationToken ct = default)
    {
        page = Math.Max(0, page);
        size = Math.Clamp(size, 1, 100);

        var user = users.Current();
        var restrictedDept = await RestrictedDepartmentAsync(user, ct);
        var manageStandard = HasManageStandard(user);

        var baseCte = latestOnly
            ? @"WITH source AS (
                    SELECT DISTINCT ON (scope, scope_key, service_type) *
                    FROM pricing.price_list
                    ORDER BY scope, scope_key, service_type, list_version DESC
                )"
            : "WITH source AS (SELECT * FROM pricing.price_list)";

        var where = @"
            WHERE (@scope::text IS NULL OR scope = @scope)
              AND (@scopeId::uuid IS NULL OR scope_id = @scopeId)
              AND (@serviceType::text IS NULL OR service_type = @serviceType)
              AND (@status::text IS NULL OR status = @status)
              AND (@validAt::date IS NULL OR (valid_from <= @validAt AND (valid_to IS NULL OR valid_to >= @validAt)))
              AND (
                    (scope IN ('GLOBAL', 'SERVICE_GROUP')
                     AND (status IN ('APPROVED', 'EFFECTIVE', 'SUPERSEDED', 'EXPIRED')
                          OR @manageStandard
                          OR (@restrictedDept::uuid IS NOT NULL AND owner_department_id = @restrictedDept)
                          OR (@restrictedDept::uuid IS NULL AND status = 'SUBMITTED')))
                 OR (scope NOT IN ('GLOBAL', 'SERVICE_GROUP')
                     AND (@restrictedDept::uuid IS NULL
                          OR owner_department_id IS NULL
                          OR owner_department_id = @restrictedDept))
              )";

        var args = new { scope, scopeId, serviceType, status, validAt, restrictedDept, manageStandard, limit = size, offset = page * size };

        var total = (await db.QueryAsync<long>($"{baseCte} SELECT count(*) FROM source {where}", args, ct)).Single();
        var items = await db.QueryAsync<PriceListRow>($@"
            {baseCte}
            SELECT id, code, scope, scope_id AS ScopeId, service_type AS ServiceType, name,
                   list_version AS ListVersion, revision_number AS RevisionNumber, currency, status,
                   valid_from AS ValidFrom, valid_to AS ValidTo, used_in_billing AS UsedInBilling, version
            FROM source
            {where}
            ORDER BY created_at DESC, code DESC
            LIMIT @limit OFFSET @offset",
            args,
            ct);

        return PageResponse<PriceListRow>.Of(items, total, page, size);
    }

    public async Task<PriceListDetail> GetAsync(Guid id, CancellationToken ct = default)
    {
        var row = await LoadHeaderAsync(id, locked: false, ct);
        await EnsureCanReadAsync(row, ct);
        return await BuildDetailAsync(row, ct);
    }

    public Task<PriceListDetail> CreateAsync(CreatePriceListInput input, CancellationToken ct = default) =>
        tx.ExecuteAsync(async token =>
        {
            var user = users.Current();
            var scope = ValidateHeaderInputs(
                input.Scope,
                input.ScopeId,
                input.ServiceType,
                input.Name,
                input.Currency,
                input.ValidFrom,
                input.ValidTo,
                user);

            var ownerDepartmentId = await ValidateScopeTargetAsync(
                scope.Scope, scope.ScopeId, scope.ServiceType, input.ValidFrom, input.ValidTo, user, token);

            var lines = await ValidateLinesAsync(scope.Scope, scope.ServiceType, input.Lines ?? [], token);
            await db.LockChainAsync(scope.Scope, scope.ScopeId, scope.ServiceType, token);

            var id = Guid.CreateVersion7();
            var seq = (await db.QueryAsync<long>("SELECT nextval('pricing.price_list_code_seq')", ct: token)).Single();
            var year = clock.Today().Year;
            var code = $"BG-{year}-{seq:D6}";

            var listVersion = (await db.QueryAsync<int>(@"
                SELECT COALESCE(max(list_version), 0) + 1
                FROM pricing.price_list
                WHERE scope = @Scope
                  AND scope_key = COALESCE(@ScopeId, '00000000-0000-0000-0000-000000000000'::uuid)
                  AND service_type = @ServiceType",
                new { scope.Scope, scope.ScopeId, scope.ServiceType },
                token)).Single();

            await db.ExecuteAsync(@"
                INSERT INTO pricing.price_list(
                    id, code, scope, scope_id, service_type, name, list_version, revision_number,
                    currency, status, valid_from, valid_to, owner_department_id, note, created_by)
                VALUES(
                    @id, @code, @Scope, @ScopeId, @ServiceType, @Name, @listVersion, 0,
                    @Currency, 'DRAFT', @ValidFrom, @ValidTo, @deptId, @Note, @actor)",
                new
                {
                    id,
                    code,
                    scope.Scope,
                    scope.ScopeId,
                    scope.ServiceType,
                    scope.Name,
                    listVersion,
                    scope.Currency,
                    input.ValidFrom,
                    input.ValidTo,
                    deptId = ownerDepartmentId,
                    Note = input.Note?.Trim(),
                    actor = user.Id,
                },
                token);

            await InsertLinesAsync(id, lines, token);
            await db.RecordAuditAsync(id, user.Id, "CREATED", token);

            var created = await LoadHeaderAsync(id, locked: false, token);
            await audit.AppendAsync(new(AuditKind.BUSINESS, user.Id, user.FullName, "PRICE_LIST", id, "PRICE_LIST", id,
                "PRICE_LIST_CREATED", ToStatus: "DRAFT", Payload: new { created.Code, created.Scope, created.ScopeId, created.ServiceType, created.ListVersion }), token);
            return await BuildDetailAsync(created, token);
        }, ct);

    public Task<PriceListDetail> UpdateHeaderAsync(
        Guid id,
        long expectedVersion,
        UpdatePriceListHeaderInput input,
        CancellationToken ct = default) =>
        tx.ExecuteAsync(async token =>
        {
            var user = users.Current();
            var existing = await LoadHeaderAsync(id, locked: true, token);
            await EnsureCanEditAsync(existing, expectedVersion, user, token);

            var validated = ValidateHeaderInputs(
                input.Scope ?? existing.Scope,
                input.Scope == "GLOBAL" ? null : (input.ScopeId ?? existing.ScopeId),
                input.ServiceType ?? existing.ServiceType,
                input.Name,
                input.Currency ?? existing.Currency,
                input.ValidFrom,
                input.ValidTo,
                user);

            // Scope identity is always immutable; currency can change only on an initial v1 draft.
            var canChangeCurrency = existing.ListVersion == 1 && existing.PreviousVersionId is null;
            if (validated.Scope != existing.Scope
                || validated.ScopeId != existing.ScopeId
                || validated.ServiceType != existing.ServiceType
                || (!canChangeCurrency && validated.Currency != existing.Currency))
            {
                throw new DomainException(PricingErrorCode.ScopeInvalid, "Không được thay đổi phạm vi, đối tượng, nhóm dịch vụ hoặc tiền tệ của chuỗi bảng giá.");
            }

            await ValidateScopeTargetAsync(
                existing.Scope, existing.ScopeId, existing.ServiceType, input.ValidFrom, input.ValidTo, user, token);

            if (existing.PreviousVersionId is { } previousId)
            {
                var parent = await LoadHeaderAsync(previousId, locked: true, token);
                PricingApproval.ValidateNewVersionDates(parent.ValidFrom, parent.ValidTo, parent.BilledThrough, input.ValidFrom);
            }

            var before = await db.SnapshotAsync(id, token);
            await db.ExecuteAsync(@"
                UPDATE pricing.price_list
                SET name = @Name,
                    currency = @Currency,
                    valid_from = @ValidFrom,
                    valid_to = @ValidTo,
                    note = @Note,
                    updated_at = now(),
                    updated_by = @actor,
                    version = version + 1
                WHERE id = @id",
                new
                {
                    id,
                    validated.Name,
                    validated.Currency,
                    input.ValidFrom,
                    input.ValidTo,
                    Note = input.Note?.Trim(),
                    actor = user.Id,
                },
                token);

            await db.RecordAuditAsync(id, user.Id, "HEADER_UPDATED", token, beforeSnapshot: before);
            await audit.AppendAsync(new(AuditKind.BUSINESS, user.Id, user.FullName, "PRICE_LIST", id, "PRICE_LIST", id,
                "PRICE_LIST_HEADER_UPDATED", FromStatus: existing.Status, ToStatus: existing.Status,
                Before: SnapshotObject(before), After: SnapshotObject(await db.SnapshotAsync(id, token))), token);
            var updated = await LoadHeaderAsync(id, locked: false, token);
            return await BuildDetailAsync(updated, token);
        }, ct);

    public Task<PriceListDetail> ReplaceLinesAsync(
        Guid id,
        long expectedVersion,
        IReadOnlyList<LineInput> inputs,
        CancellationToken ct = default) =>
        tx.ExecuteAsync(async token =>
        {
            var user = users.Current();
            var existing = await LoadHeaderAsync(id, locked: true, token);
            await EnsureCanEditAsync(existing, expectedVersion, user, token);

            var lines = await ValidateLinesAsync(existing.Scope, existing.ServiceType, inputs, token);
            var before = await db.SnapshotAsync(id, token);

            await db.ExecuteAsync("DELETE FROM pricing.price_list_line WHERE price_list_id = @id", new { id }, token);
            await InsertLinesAsync(id, lines, token);
            await db.ExecuteAsync(
                "UPDATE pricing.price_list SET updated_at = now(), updated_by = @actor, version = version + 1 WHERE id = @id",
                new { id, actor = user.Id },
                token);

            await db.RecordAuditAsync(id, user.Id, "LINES_REPLACED", token, beforeSnapshot: before);
            await audit.AppendAsync(new(AuditKind.BUSINESS, user.Id, user.FullName, "PRICE_LIST", id, "PRICE_LIST", id,
                "PRICE_LIST_LINES_REPLACED", FromStatus: existing.Status, ToStatus: existing.Status,
                Before: SnapshotObject(before), After: SnapshotObject(await db.SnapshotAsync(id, token))), token);
            var updated = await LoadHeaderAsync(id, locked: false, token);
            return await BuildDetailAsync(updated, token);
        }, ct);

    public Task<SubmitPriceListResult> SubmitAsync(Guid id, CancellationToken ct = default) =>
        tx.ExecuteAsync(async token =>
        {
            var user = users.Current();
            var initial = await LoadHeaderAsync(id, locked: false, token);
            await db.LockChainAsync(initial.Scope, initial.ScopeId, initial.ServiceType, token);

            var existing = await LoadHeaderAsync(id, locked: true, token);
            await EnsureCanEditAsync(existing, expectedVersion: null, user, token);
            await ValidateScopeTargetAsync(
                existing.Scope, existing.ScopeId, existing.ServiceType, existing.ValidFrom, existing.ValidTo, user, token);

            var lines = await LoadLinesAsync(id, token);
            if (lines.Count == 0)
                throw new DomainException(PricingErrorCode.EmptyLines, "Cần ít nhất một dòng giá hợp lệ trước khi gửi duyệt.");

            await ValidateLinesAsync(
                existing.Scope,
                existing.ServiceType,
                lines.Select(l => new LineInput(l.ServiceCode, l.UnitPrice, l.Uom, l.MinQty, l.Note)).ToList(),
                token);

            PriceListHeaderRow? previous = null;
            IReadOnlyList<PriceLineDto>? previousLines = null;
            if (existing.PreviousVersionId is { } prevId)
            {
                previous = await LoadHeaderAsync(prevId, locked: true, token);
                PricingApproval.ValidateNewVersionDates(previous.ValidFrom, previous.ValidTo, previous.BilledThrough, existing.ValidFrom);
                previousLines = await LoadLinesAsync(prevId, token);
            }

            var overlap = await CheckOverlapInternalAsync(
                existing.Scope,
                existing.ScopeId,
                existing.ServiceType,
                existing.ValidFrom,
                existing.ValidTo,
                excludeId: id,
                previousId: previous?.Id,
                token);
            if (!overlap.Ok)
                throw new DomainException(PricingErrorCode.Overlap, $"Trùng thời gian hiệu lực với: {string.Join(", ", overlap.Conflicts)}.");

            PriceListTransitions.Ensure(existing.Status, "SUBMITTED");

            var maxDelta = ComputeMaxDecreasePct(lines, previousLines);
            var vars = new Dictionary<string, object?>
            {
                ["scope"] = existing.Scope,
                ["serviceType"] = existing.ServiceType,
                ["maxDeltaPct"] = maxDelta,
                ["amount"] = lines.Sum(l => l.UnitPrice),
            };

            var before = await db.SnapshotAsync(id, token);
            await db.ExecuteAsync(@"
                UPDATE pricing.price_list
                SET status = 'SUBMITTED',
                    version = version + 1,
                    updated_at = now(),
                    updated_by = @actor
                WHERE id = @id",
                new { id, actor = user.Id },
                token);
            await db.RecordAuditAsync(id, user.Id, "SUBMITTED", token, beforeSnapshot: before);

            var progress = await workflow.ProgressOfAsync("PRICE_LIST", id, token);
            var started = progress?.Status == "REVISION_REQUESTED"
                ? await workflow.ResubmitAsync("PRICE_LIST", id, user.Id, vars, token)
                : await workflow.StartAsync(new StartWorkflowCommand("PRICE_LIST", id, user.Id, vars), token);

            // Callbacks can immediately approve a conditional workflow; only update workflow_instance_id without clobbering status.
            await db.ExecuteAsync(
                "UPDATE pricing.price_list SET workflow_instance_id = @instanceId WHERE id = @id",
                new { id, instanceId = started.InstanceId },
                token);

            var after = await LoadHeaderAsync(id, locked: false, token);
            await events.PublishAsync(
                new PriceListSubmitted(
                    metadata.Create(),
                    existing.Id,
                    existing.Code,
                    existing.Scope,
                    existing.ScopeId,
                    existing.ServiceType,
                    existing.ListVersion,
                    user.Id),
                token);

            return new SubmitPriceListResult(
                id,
                after.Status,
                started.InstanceId,
                started.CurrentStepOrder,
                started.CurrentStepName,
                started.AssigneeIds);
        }, ct);

    public Task<PriceListDetail> ReviseAsync(Guid id, CancellationToken ct = default) =>
        TransitionAsync(id, action: "revise", reason: null, ct);

    public Task<PriceListDetail> CancelAsync(Guid id, string? reason = null, CancellationToken ct = default) =>
        TransitionAsync(id, action: "cancel", reason: reason, ct);

    public Task<PriceListDetail> NewVersionAsync(Guid id, NewVersionInput input, CancellationToken ct = default) =>
        tx.ExecuteAsync(async token =>
        {
            var user = users.Current();
            var snapshot = await LoadHeaderAsync(id, locked: false, token);
            await EnsureDepartmentAndScopePermissionAsync(snapshot, user, token);

            // Always acquire chain lock before row lock (same lock order as Submit/Approval).
            await db.LockChainAsync(snapshot.Scope, snapshot.ScopeId, snapshot.ServiceType, token);

            var baseRow = await LoadHeaderAsync(id, locked: true, token);
            if (baseRow.Status is not ("APPROVED" or "EFFECTIVE") || baseRow.SupersededById is not null)
                throw new DomainException(PricingErrorCode.VersionNotLatest, "Chỉ được tạo phiên bản thay thế từ phiên bản mới nhất đã duyệt.");

            var chain = await LoadChainVersionsAsync(baseRow.Scope, baseRow.ScopeId, baseRow.ServiceType, token);
            if (chain.Any(v => v.ListVersion > baseRow.ListVersion && v.Status != "CANCELLED"))
                throw new DomainException(PricingErrorCode.VersionConflict, "Chuỗi bảng giá đã có phiên bản mới hơn đang soạn hoặc đã duyệt.");

            PricingApproval.ValidateNewVersionDates(baseRow.ValidFrom, baseRow.ValidTo, baseRow.BilledThrough, input.ValidFrom);
            await ValidateScopeTargetAsync(
                baseRow.Scope, baseRow.ScopeId, baseRow.ServiceType, input.ValidFrom, baseRow.ValidTo, user, token);

            var nextListVersion = chain.Max(v => v.ListVersion) + 1;
            var nextId = Guid.CreateVersion7();
            var seq = (await db.QueryAsync<long>("SELECT nextval('pricing.price_list_code_seq')", ct: token)).Single();
            var year = clock.Today().Year;
            var code = $"BG-{year}-{seq:D6}";

            await db.ExecuteAsync(@"
                INSERT INTO pricing.price_list(
                    id, code, scope, scope_id, service_type, name, list_version, revision_number,
                    currency, status, valid_from, valid_to, previous_version_id, owner_department_id, note, created_by)
                VALUES(
                    @nextId, @code, @Scope, @ScopeId, @ServiceType, @Name, @nextListVersion, 0,
                    @Currency, 'DRAFT', @ValidFrom, @ValidTo, @previousId, @OwnerDepartmentId, @Note, @actor)",
                new
                {
                    nextId,
                    code,
                    baseRow.Scope,
                    baseRow.ScopeId,
                    baseRow.ServiceType,
                    baseRow.Name,
                    nextListVersion,
                    baseRow.Currency,
                    input.ValidFrom,
                    baseRow.ValidTo,
                    previousId = baseRow.Id,
                    baseRow.OwnerDepartmentId,
                    baseRow.Note,
                    actor = user.Id,
                },
                token);

            if (input.CopyLines)
            {
                var baseLines = await LoadLinesAsync(baseRow.Id, token);
                var copiedInputs = baseLines
                    .Select(l => new LineInput(l.ServiceCode, l.UnitPrice, l.Uom, l.MinQty, l.Note))
                    .ToList();
                await InsertLinesAsync(nextId, copiedInputs, token);
            }

            await db.RecordAuditAsync(nextId, user.Id, "CREATED", token);
            await audit.AppendAsync(new(AuditKind.BUSINESS, user.Id, user.FullName, "PRICE_LIST", nextId, "PRICE_LIST", nextId,
                "PRICE_LIST_VERSION_CREATED", ToStatus: "DRAFT", Payload: new { code, previousPriceListId = baseRow.Id, nextListVersion }), token);
            var created = await LoadHeaderAsync(nextId, locked: false, token);
            return await BuildDetailAsync(created, token);
        }, ct);

    public async Task<ContractTarget> CheckContractAccessAsync(Guid contractId, CancellationToken ct = default)
    {
        var result = await contracts.FindAsync(contractId, ct)
            ?? throw new DomainException(PricingErrorCode.NotFound, "Không tìm thấy hợp đồng.");
        var restrictedDept = await RestrictedDepartmentAsync(users.Current(), ct);
        if (restrictedDept is not null && result.OwnerDepartmentId != restrictedDept)
            throw new DomainException(SysErrorCode.SYS_FORBIDDEN, "Bạn không có quyền truy cập hợp đồng của phòng ban khác.");
        return result;
    }

    public async Task<CustomerTarget> CheckCustomerAccessAsync(Guid customerId, CancellationToken ct = default)
    {
        var result = await customers.FindAsync(customerId, ct)
            ?? throw new DomainException(PricingErrorCode.NotFound, "Không tìm thấy khách hàng.");
        var restrictedDept = await RestrictedDepartmentAsync(users.Current(), ct);
        if (restrictedDept is not null && result.OwnerDepartmentId != restrictedDept)
            throw new DomainException(SysErrorCode.SYS_FORBIDDEN, "Bạn không có quyền truy cập khách hàng của phòng ban khác.");
        return result;
    }

    internal async Task<Guid> InsertFromAddendumAsync(
        Guid contractId,
        string serviceType,
        string name,
        string currency,
        LocalDate validFrom,
        LocalDate? validTo,
        string note,
        int listVersion,
        Guid? previousVersionId,
        Guid addendumId,
        Guid ownerDepartmentId,
        IReadOnlyList<LineInput> lines,
        CancellationToken ct)
    {
        var id = Guid.CreateVersion7();
        var seq = (await db.QueryAsync<long>("SELECT nextval('pricing.price_list_code_seq')", ct: ct)).Single();
        var year = clock.Today().Year;
        var code = $"BG-{year}-{seq:D6}";
        var user = users.Current();
        var actor = user.Id;
        var actorName = string.IsNullOrWhiteSpace(user.FullName) ? "Hệ thống" : user.FullName;

        await db.ExecuteAsync(@"
            INSERT INTO pricing.price_list(
                id, code, scope, scope_id, service_type, name, list_version, revision_number,
                currency, status, valid_from, valid_to, previous_version_id, source_addendum_id,
                owner_department_id, note, created_by)
            VALUES(
                @id, @code, 'CONTRACT', @contractId, @serviceType, @name, @listVersion, 0,
                @currency, 'DRAFT', @validFrom, @validTo, @previousVersionId, @addendumId,
                @ownerDepartmentId, @note, @actor)",
            new
            {
                id,
                code,
                contractId,
                serviceType,
                name,
                listVersion,
                currency,
                validFrom,
                validTo,
                previousVersionId,
                addendumId,
                ownerDepartmentId,
                note,
                actor,
            },
            ct);

        await InsertLinesAsync(id, lines, ct);
        await db.RecordAuditAsync(id, actor, "CREATED_FROM_ADDENDUM", ct, comment: $"sourceAddendumId={addendumId}");
        await audit.AppendAsync(new(AuditKind.BUSINESS, actor == Guid.Empty ? null : actor, actorName,
            "PRICE_LIST", id, "PRICE_LIST", id, "PRICE_LIST_CREATED_FROM_ADDENDUM",
            ToStatus: "DRAFT", Note: $"sourceAddendumId={addendumId}",
            Payload: new { code, contractId, serviceType, listVersion, previousVersionId, addendumId }), ct);
        return id;
    }

    private sealed record ChainVersionRow(
        Guid Id,
        string Code,
        int ListVersion,
        int RevisionNumber,
        string Status,
        LocalDate ValidFrom,
        LocalDate? ValidTo,
        Guid? PreviousVersionId,
        Guid? SupersededById,
        Guid? SourceAddendumId,
        Guid? OwnerDepartmentId);

    public async Task<IReadOnlyList<VersionItemDto>> VersionsAsync(Guid id, CancellationToken ct = default)
    {
        var row = await LoadHeaderAsync(id, locked: false, ct);
        await EnsureCanReadAsync(row, ct);
        var user = users.Current();
        var restrictedDept = await RestrictedDepartmentAsync(user, ct);
        var versions = await LoadChainVersionRowsAsync(row.Scope, row.ScopeId, row.ServiceType, ct);
        var visible = new List<VersionItemDto>(versions.Count);
        foreach (var v in versions)
        {
            if (await CanReadAsync(row.Scope, v.Status, v.OwnerDepartmentId, v.Id, user, restrictedDept, ct))
            {
                visible.Add(new VersionItemDto(
                    v.Id, v.Code, v.ListVersion, v.RevisionNumber, v.Status,
                    v.ValidFrom, v.ValidTo, v.PreviousVersionId, v.SupersededById, v.SourceAddendumId));
            }
        }
        return visible;
    }

    public async Task<PriceComparisonDto> CompareAsync(Guid id, Guid otherId, CancellationToken ct = default)
    {
        var a = await GetAsync(id, ct);
        var b = await GetAsync(otherId, ct);

        if (a.Scope != b.Scope || a.ScopeId != b.ScopeId || a.ServiceType != b.ServiceType)
            throw new DomainException(PricingErrorCode.ScopeInvalid, "Chỉ được so sánh các phiên bản trong cùng một chuỗi bảng giá.");

        return BuildComparison(a, b);
    }

    public static PriceComparisonDto BuildComparison(PriceListDetail a, PriceListDetail b)
    {
        var left = a.Lines.ToDictionary(l => l.ServiceCode, StringComparer.Ordinal);
        var right = b.Lines.ToDictionary(l => l.ServiceCode, StringComparer.Ordinal);

        var lines = left.Keys.Union(right.Keys, StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Select(code =>
            {
                var l = left.GetValueOrDefault(code);
                var r = right.GetValueOrDefault(code);
                var change = l is null
                    ? "ADDED"
                    : r is null
                        ? "REMOVED"
                        : (l.UnitPrice != r.UnitPrice || l.MinQty != r.MinQty || l.Uom != r.Uom || l.Note != r.Note)
                            ? "CHANGED"
                            : "UNCHANGED";

                decimal? deltaPct = l is { UnitPrice: > 0 } && r is not null
                    ? decimal.Round((r.UnitPrice - l.UnitPrice) * 100m / l.UnitPrice, 2)
                    : null;

                return new CompareLineDto(code, change, l?.UnitPrice, r?.UnitPrice, deltaPct);
            })
            .ToList();

        var headerChanges = new Dictionary<string, string?[]>();
        void AddHeaderDiff(string key, string? l, string? r)
        {
            if (l != r)
                headerChanges[key] = [l, r];
        }

        AddHeaderDiff("name", a.Name, b.Name);
        AddHeaderDiff("validFrom", a.ValidFrom.ToString("yyyy-MM-dd", null), b.ValidFrom.ToString("yyyy-MM-dd", null));
        AddHeaderDiff("validTo", a.ValidTo?.ToString("yyyy-MM-dd", null), b.ValidTo?.ToString("yyyy-MM-dd", null));
        AddHeaderDiff("note", a.Note, b.Note);

        return new PriceComparisonDto(
            new CompareSideDto(a.Id, a.Code, a.ListVersion),
            new CompareSideDto(b.Id, b.Code, b.ListVersion),
            lines,
            headerChanges);
    }

    public async Task<IReadOnlyList<PriceReference>> HistoryAsync(
        string scope,
        Guid? scopeId,
        string serviceType,
        CancellationToken ct = default)
    {
        if (!ValidScopes.Contains(scope))
            throw new DomainException(PricingErrorCode.ScopeInvalid, "Phạm vi bảng giá không hợp lệ.");

        var normalizedScopeId = scope == "GLOBAL" ? (Guid?)null : scopeId;
        var normalizedType = scope == "GLOBAL" ? "*" : serviceType;

        var rows = await db.QueryAsync<PriceListHeaderRow>(@"
            SELECT id, code, scope, scope_id AS ScopeId, service_type AS ServiceType, name,
                   list_version AS ListVersion, revision_number AS RevisionNumber, currency, status,
                   valid_from AS ValidFrom, valid_to AS ValidTo, used_in_billing AS UsedInBilling,
                   billed_through AS BilledThrough, previous_version_id AS PreviousVersionId,
                   superseded_by_id AS SupersededById, source_addendum_id AS SourceAddendumId,
                   workflow_instance_id AS WorkflowInstanceId, owner_department_id AS OwnerDepartmentId,
                   created_by AS CreatedBy, note, version, created_at AS CreatedAt, updated_at AS UpdatedAt
            FROM pricing.price_list
            WHERE scope = @scope
              AND scope_key = COALESCE(@normalizedScopeId, '00000000-0000-0000-0000-000000000000'::uuid)
              AND service_type = @normalizedType
            ORDER BY list_version DESC",
            new { scope, normalizedScopeId, normalizedType },
            ct);

        var user = users.Current();
        var restrictedDept = await RestrictedDepartmentAsync(user, ct);
        var visible = new List<PriceReference>(rows.Count);
        foreach (var p in rows)
        {
            if (!StandardScopes.Contains(p.Scope))
                await EnsureCanReadAsync(p, ct);
            else if (!await CanReadAsync(p.Scope, p.Status, p.OwnerDepartmentId, p.Id, user, restrictedDept, ct))
                continue;

            visible.Add(new PriceReference(
                p.Id,
                p.Code,
                p.Scope,
                p.ScopeId,
                p.ServiceType,
                p.ListVersion,
                p.Status,
                p.ValidFrom,
                p.ValidTo,
                p.Currency,
                p.SourceAddendumId));
        }

        return visible;
    }

    public async Task<ExpiringPriceListPage> GetExpiringPriceListsAsync(
        LocalDate fromDate,
        LocalDate toDate,
        ExpiringPriceListCursor? cursor = null,
        int limit = 100,
        CancellationToken ct = default)
    {
        if (fromDate > toDate)
            return new ExpiringPriceListPage(Array.Empty<ExpiringPriceListItem>(), null, false);

        var pageSize = Math.Clamp(limit, 1, 500);
        var take = pageSize + 1;

        var cursorFilter = cursor is null
            ? string.Empty
            : "AND (valid_to, id) > (@cursorValidTo, @cursorId)";

        var rows = await db.QueryAsync<ExpiringPriceListItem>($@"
            SELECT id AS Id,
                   code AS Code,
                   name AS Name,
                   scope AS Scope,
                   scope_id AS ScopeId,
                   valid_to AS ValidTo,
                   created_by AS OwnerId,
                   owner_department_id AS OwnerDepartmentId
            FROM pricing.price_list
            WHERE status = 'EFFECTIVE'
              AND valid_to IS NOT NULL
              AND valid_to >= @fromDate
              AND valid_to <= @toDate
              {cursorFilter}
            ORDER BY valid_to ASC, id ASC
            LIMIT @take",
            cursor is null
                ? new { fromDate, toDate, take }
                : new { fromDate, toDate, cursorValidTo = cursor.ValidTo, cursorId = cursor.Id, take },
            ct);

        return BuildExpiringPage(rows, pageSize);
    }

    public static ExpiringPriceListPage BuildExpiringPage(
        IReadOnlyList<ExpiringPriceListItem> rows,
        int pageSize)
    {
        if (rows.Count <= pageSize)
            return new ExpiringPriceListPage(rows, null, false);

        var items = rows.Take(pageSize).ToList();
        var last = items[^1];
        return new ExpiringPriceListPage(items, new ExpiringPriceListCursor(last.ValidTo, last.Id), true);
    }

    public async Task<IReadOnlyList<PriceAuditDto>> HistoryAsync(Guid id, CancellationToken ct = default)
    {
        var row = await LoadHeaderAsync(id, locked: false, ct);
        await EnsureCanReadAsync(row, ct);

        var rows = await db.QueryAsync<AuditHistoryRow>(@"
            SELECT h.id,
                   h.occurred_at AS At,
                   h.actor_name AS ActorName,
                   h.action,
                   h.comment,
                   h.snapshot::text AS Snapshot,
                   h.before_snapshot::text AS BeforeSnapshot
            FROM pricing.price_list_history h
            WHERE h.price_list_id = @id
            ORDER BY h.occurred_at DESC, h.id DESC
            LIMIT 200",
            new { id },
            ct);

        return rows.Select(r => new PriceAuditDto(
            r.Id,
            r.At,
            r.ActorName,
            r.Action,
            r.Comment,
            JsonSerializer.Deserialize<JsonElement>(r.Snapshot),
            r.BeforeSnapshot is null ? null : JsonSerializer.Deserialize<JsonElement>(r.BeforeSnapshot))).ToList();
    }

    public async Task<OverlapResult> OverlapCheckAsync(
        string scope,
        Guid? scopeId,
        string serviceType,
        LocalDate validFrom,
        LocalDate? validTo,
        Guid? excludeId,
        CancellationToken ct = default)
    {
        if (!ValidScopes.Contains(scope))
            throw new DomainException(PricingErrorCode.ScopeInvalid, "Phạm vi bảng giá không hợp lệ.");
        if (validTo is not null && validFrom > validTo)
            throw new DomainException(PricingErrorCode.InvalidRange, "Ngày bắt đầu hiệu lực không được lớn hơn ngày kết thúc.");

        Guid? previousId = null;
        if (excludeId is { } id)
        {
            var existing = await LoadHeaderAsync(id, locked: false, ct);
            await EnsureCanReadAsync(existing, ct);
            if (existing.Scope != scope || existing.ScopeId != (scope == "GLOBAL" ? null : scopeId) || existing.ServiceType != (scope == "GLOBAL" ? "*" : serviceType))
                throw new DomainException(PricingErrorCode.ScopeInvalid, "Phạm vi kiểm tra không khớp bảng giá.");
            previousId = existing.PreviousVersionId;
        }
        else if (scope == "CONTRACT")
        {
            if (scopeId is null)
                throw new DomainException(PricingErrorCode.ScopeInvalid, "Bảng giá CONTRACT phải chỉ rõ scopeId.");
            await CheckContractAccessAsync(scopeId.Value, ct);
        }
        else if (scope == "CUSTOMER")
        {
            if (scopeId is null)
                throw new DomainException(PricingErrorCode.ScopeInvalid, "Bảng giá CUSTOMER phải chỉ rõ scopeId.");
            await CheckCustomerAccessAsync(scopeId.Value, ct);
        }

        return await CheckOverlapInternalAsync(scope, scopeId, serviceType, validFrom, validTo, excludeId, previousId, ct);
    }

    private Task<PriceListDetail> TransitionAsync(Guid id, string action, string? reason, CancellationToken ct) =>
        tx.ExecuteAsync(async token =>
        {
            var user = users.Current();
            var existing = await LoadHeaderAsync(id, locked: true, token);
            await EnsureDepartmentAndScopePermissionAsync(existing, user, token);

            if (existing.UsedInBilling)
                throw new DomainException(PricingErrorCode.UsedInBilling, "Bảng giá đã dùng lập bảng thanh toán, không thể chỉnh sửa hoặc hủy.");

            string nextStatus;
            int nextRevision = existing.RevisionNumber;
            string auditAction;

            if (action == "revise" && existing.Status == "REJECTED")
            {
                PriceListTransitions.Ensure(existing.Status, "DRAFT");
                nextStatus = "DRAFT";
                nextRevision = existing.RevisionNumber + 1;
                auditAction = "REVISED";
            }
            else if (action == "cancel" && existing.Status == "DRAFT" && existing.WorkflowInstanceId is null && existing.RevisionNumber == 0)
            {
                PriceListTransitions.Ensure(existing.Status, "CANCELLED");
                nextStatus = "CANCELLED";
                auditAction = "CANCELLED";
            }
            else
            {
                throw new DomainException(PricingErrorCode.InvalidTransition, "Không thể thực hiện thao tác ở trạng thái hiện tại.");
            }

            var before = await db.SnapshotAsync(id, token);
            await db.ExecuteAsync(@"
                UPDATE pricing.price_list
                SET status = @nextStatus,
                    revision_number = @nextRevision,
                    version = version + 1,
                    updated_at = now(),
                    updated_by = @actor
                WHERE id = @id",
                new { id, nextStatus, nextRevision, actor = user.Id },
                token);

            await db.RecordAuditAsync(id, user.Id, auditAction, token, comment: reason?.Trim(), beforeSnapshot: before);
            var sharedAction = action == "revise" ? "PRICE_LIST_REVISED" : "PRICE_LIST_CANCELLED";
            await audit.AppendAsync(new(AuditKind.BUSINESS, user.Id, user.FullName, "PRICE_LIST", id, "PRICE_LIST", id,
                sharedAction, FromStatus: existing.Status, ToStatus: nextStatus, Note: reason?.Trim(),
                Before: SnapshotObject(before), After: SnapshotObject(await db.SnapshotAsync(id, token))), token);
            var updated = await LoadHeaderAsync(id, locked: false, token);
            return await BuildDetailAsync(updated, token);
        }, ct);

    private async Task<OverlapResult> CheckOverlapInternalAsync(
        string scope,
        Guid? scopeId,
        string serviceType,
        LocalDate validFrom,
        LocalDate? validTo,
        Guid? excludeId,
        Guid? previousId,
        CancellationToken ct)
    {
        var normalizedScopeId = scope == "GLOBAL" ? (Guid?)null : scopeId;
        var normalizedType = scope == "GLOBAL" ? "*" : serviceType;

        var conflicts = await db.QueryAsync<string>(@"
            SELECT code
            FROM pricing.price_list
            WHERE scope = @scope
              AND scope_key = COALESCE(@normalizedScopeId, '00000000-0000-0000-0000-000000000000'::uuid)
              AND service_type = @normalizedType
              AND status IN ('APPROVED', 'EFFECTIVE', 'SUPERSEDED', 'EXPIRED')
              AND (@excludeId::uuid IS NULL OR id <> @excludeId)
              AND (@previousId::uuid IS NULL OR id <> @previousId)
              AND daterange(valid_from, valid_to, '[]') && daterange(@validFrom, @validTo, '[]')
            ORDER BY valid_from, code",
            new { scope, normalizedScopeId, normalizedType, validFrom, validTo, excludeId, previousId },
            ct);

        return new OverlapResult(conflicts.Count == 0, conflicts);
    }

    private static System.Text.Json.JsonElement SnapshotObject(string json)
    {
        using var document = System.Text.Json.JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static decimal ComputeMaxDecreasePct(
        IReadOnlyList<PriceLineDto> current,
        IReadOnlyList<PriceLineDto>? previous)
    {
        if (previous is null || previous.Count == 0)
            return 0m;

        var oldPrices = previous.ToDictionary(l => l.ServiceCode, l => l.UnitPrice, StringComparer.Ordinal);
        var max = 0m;
        foreach (var line in current)
        {
            if (oldPrices.TryGetValue(line.ServiceCode, out var oldPrice) && oldPrice > 0m)
            {
                var delta = decimal.Round((oldPrice - line.UnitPrice) * 100m / oldPrice, 2);
                if (delta > max)
                    max = delta;
            }
        }
        return max;
    }

    private async Task<PriceListHeaderRow> LoadHeaderAsync(Guid id, bool locked, CancellationToken ct)
    {
        var sql = @"
            SELECT id, code, scope, scope_id AS ScopeId, service_type AS ServiceType, name,
                   list_version AS ListVersion, revision_number AS RevisionNumber, currency, status,
                   valid_from AS ValidFrom, valid_to AS ValidTo, used_in_billing AS UsedInBilling,
                   billed_through AS BilledThrough, previous_version_id AS PreviousVersionId,
                   superseded_by_id AS SupersededById, source_addendum_id AS SourceAddendumId,
                   workflow_instance_id AS WorkflowInstanceId, owner_department_id AS OwnerDepartmentId,
                   created_by AS CreatedBy, note, version, created_at AS CreatedAt, updated_at AS UpdatedAt
            FROM pricing.price_list
            WHERE id = @id" + (locked ? " FOR UPDATE" : "");

        return await db.QuerySingleOrDefaultAsync<PriceListHeaderRow>(sql, new { id }, ct)
            ?? throw new DomainException(PricingErrorCode.NotFound, "Không tìm thấy bảng giá.");
    }

    private Task<List<ChainVersionRow>> LoadChainVersionRowsAsync(
        string scope,
        Guid? scopeId,
        string serviceType,
        CancellationToken ct) =>
        db.QueryAsync<ChainVersionRow>(@"
            SELECT id,
                   code,
                   list_version AS ListVersion,
                   revision_number AS RevisionNumber,
                   status,
                   valid_from AS ValidFrom,
                   valid_to AS ValidTo,
                   previous_version_id AS PreviousVersionId,
                   superseded_by_id AS SupersededById,
                   source_addendum_id AS SourceAddendumId,
                   owner_department_id AS OwnerDepartmentId
            FROM pricing.price_list
            WHERE scope = @scope
              AND scope_key = COALESCE(@scopeId, '00000000-0000-0000-0000-000000000000'::uuid)
              AND service_type = @serviceType
            ORDER BY list_version DESC",
            new { scope, scopeId, serviceType },
            ct);

    private async Task<List<VersionItemDto>> LoadChainVersionsAsync(
        string scope,
        Guid? scopeId,
        string serviceType,
        CancellationToken ct) =>
        (await LoadChainVersionRowsAsync(scope, scopeId, serviceType, ct))
            .Select(v => new VersionItemDto(
                v.Id, v.Code, v.ListVersion, v.RevisionNumber, v.Status,
                v.ValidFrom, v.ValidTo, v.PreviousVersionId, v.SupersededById, v.SourceAddendumId))
            .ToList();

    private Task<List<PriceLineDto>> LoadLinesAsync(Guid priceListId, CancellationToken ct) =>
        db.QueryAsync<PriceLineDto>(@"
            SELECT l.service_code AS ServiceCode,
                   coalesce(l.service_name_snapshot, s.name) AS ServiceName,
                   l.unit_price AS UnitPrice,
                   l.uom,
                   l.min_qty AS MinQty,
                   l.note
            FROM pricing.price_list_line l
            LEFT JOIN pricing.service s ON s.code = l.service_code
            WHERE l.price_list_id = @id
            ORDER BY l.service_code",
            new { id = priceListId },
            ct);

    private async Task<PriceListDetail> BuildDetailAsync(PriceListHeaderRow row, CancellationToken ct)
    {
        var lines = await LoadLinesAsync(row.Id, ct);
        var wf = await workflow.ProgressOfAsync("PRICE_LIST", row.Id, ct);
        var allowed = await ComputeAllowedActionsAsync(row, users.Current(), ct);

        return new PriceListDetail(
            row.Id,
            row.Code,
            row.Scope,
            row.ScopeId,
            row.ServiceType,
            row.Name,
            row.ListVersion,
            row.RevisionNumber,
            row.Currency,
            row.Status,
            row.ValidFrom,
            row.ValidTo,
            row.UsedInBilling,
            row.BilledThrough,
            row.PreviousVersionId,
            row.SupersededById,
            row.SourceAddendumId,
            row.OwnerDepartmentId,
            row.Note,
            row.Version,
            row.CreatedAt,
            row.UpdatedAt,
            lines,
            wf,
            allowed);
    }

    private async Task<Guid?> ValidateScopeTargetAsync(
        string scope,
        Guid? scopeId,
        string serviceType,
        LocalDate validFrom,
        LocalDate? validTo,
        ICurrentUser user,
        CancellationToken ct)
    {
        if (scope == "GLOBAL")
            return user.DepartmentId;

        if (scope == "SERVICE_GROUP")
        {
            var matched = await db.QuerySingleOrDefaultAsync<string>(
                "SELECT code FROM pricing.service_group WHERE id = @scopeId AND active",
                new { scopeId },
                ct);
            if (matched is null || matched != serviceType)
                throw new DomainException(PricingErrorCode.ScopeInvalid, "Nhóm dịch vụ không tồn tại hoặc không khớp serviceType.");
            return user.DepartmentId;
        }

        // For non-GLOBAL scopes, verify serviceType is a valid active group code.
        var groupExists = await db.QuerySingleOrDefaultAsync<int?>(
            "SELECT 1 FROM pricing.service_group WHERE code = @serviceType AND active",
            new { serviceType },
            ct);
        if (groupExists is null)
            throw new DomainException(PricingErrorCode.ScopeInvalid, "Nhóm dịch vụ áp dụng (serviceType) không hợp lệ.");

        var restrictedDept = await RestrictedDepartmentAsync(user, ct);
        if (scope == "CONTRACT")
        {
            var contract = await contracts.FindAsync(scopeId!.Value, ct)
                ?? throw new DomainException(PricingErrorCode.ScopeTargetInvalid, "Hợp đồng áp dụng không tồn tại.");
            if (restrictedDept is not null && contract.OwnerDepartmentId != restrictedDept)
                throw new DomainException(SysErrorCode.SYS_FORBIDDEN, "Bạn không có quyền thao tác bảng giá cho hợp đồng của phòng ban khác.");
            if (!OpenContractStatuses.Contains(contract.Status))
                throw new DomainException(PricingErrorCode.ScopeTargetInvalid, $"Không thể áp dụng bảng giá cho hợp đồng ở trạng thái '{contract.Status}'.");
            if (validFrom < contract.EffectiveFrom
                || validFrom > contract.EffectiveTo
                || (validTo is { } end && end > contract.EffectiveTo))
            {
                throw new DomainException(
                    PricingErrorCode.ScopeTargetInvalid,
                    $"Hiệu lực bảng giá phải nằm trong hiệu lực hợp đồng ({contract.EffectiveFrom:dd/MM/yyyy} – {contract.EffectiveTo:dd/MM/yyyy}).");
            }
            return contract.OwnerDepartmentId;
        }

        var customer = await customers.FindAsync(scopeId!.Value, ct)
            ?? throw new DomainException(PricingErrorCode.ScopeTargetInvalid, "Khách hàng áp dụng không tồn tại.");
        if (restrictedDept is not null && customer.OwnerDepartmentId != restrictedDept)
            throw new DomainException(SysErrorCode.SYS_FORBIDDEN, "Bạn không có quyền thao tác bảng giá cho khách hàng của phòng ban khác.");
        if (customer.Status != "ACTIVE")
            throw new DomainException(PricingErrorCode.ScopeTargetInvalid, "Chỉ được áp dụng bảng giá cho khách hàng đang hoạt động (ACTIVE).");
        return customer.OwnerDepartmentId;
    }

    private sealed record ValidatedHeader(string Scope, Guid? ScopeId, string ServiceType, string Name, string Currency);

    private static ValidatedHeader ValidateHeaderInputs(
        string? rawScope,
        Guid? scopeId,
        string? rawServiceType,
        string? rawName,
        string? rawCurrency,
        LocalDate validFrom,
        LocalDate? validTo,
        ICurrentUser user)
    {
        var scope = rawScope?.Trim() ?? "";
        if (!ValidScopes.Contains(scope))
            throw new DomainException(PricingErrorCode.ScopeInvalid, "Phạm vi bảng giá không hợp lệ.");

        if (StandardScopes.Contains(scope) && !HasManageStandard(user))
            throw new DomainException(SysErrorCode.SYS_FORBIDDEN, "Bạn không có quyền quản lý bảng giá chuẩn (GLOBAL/SERVICE_GROUP).");

        var serviceType = rawServiceType?.Trim() ?? "";
        if (scope == "GLOBAL")
        {
            if (scopeId is not null || serviceType != "*")
                throw new DomainException(PricingErrorCode.ScopeInvalid, "Bảng giá GLOBAL phải có scopeId = null và serviceType = '*'.");
        }
        else
        {
            if (scopeId is null || string.IsNullOrEmpty(serviceType))
                throw new DomainException(PricingErrorCode.ScopeInvalid, "Bảng giá ngoài GLOBAL phải chỉ rõ scopeId và serviceType.");
        }

        var name = rawName?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 255)
            throw new DomainException(SysErrorCode.SYS_VALIDATION, "Tên bảng giá không hợp lệ.");

        var currency = rawCurrency?.Trim().ToUpperInvariant() ?? "VND";
        if (!ValidCurrencies.Contains(currency))
            throw new DomainException(SysErrorCode.SYS_VALIDATION, "Tiền tệ chỉ hỗ trợ VND hoặc USD.");

        if (validFrom == default || (validTo is not null && validFrom > validTo))
            throw new DomainException(PricingErrorCode.InvalidRange, "Ngày bắt đầu hiệu lực không được lớn hơn ngày kết thúc.");

        return new ValidatedHeader(scope, scopeId, serviceType, name, currency);
    }

    private async Task<List<LineInput>> ValidateLinesAsync(
        string scope,
        string serviceType,
        IReadOnlyList<LineInput> inputs,
        CancellationToken ct)
    {
        if (inputs.Count > 1000)
            throw new DomainException(SysErrorCode.SYS_VALIDATION, "Bảng giá tối đa 1000 dòng dịch vụ.");

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var normalized = new List<LineInput>(inputs.Count);

        foreach (var line in inputs)
        {
            var code = line.ServiceCode?.Trim();
            if (string.IsNullOrEmpty(code))
                throw new DomainException(SysErrorCode.SYS_VALIDATION, "Mã dịch vụ trên dòng bảng giá không được trống.");
            if (!seen.Add(code))
                throw new DomainException(PricingErrorCode.DuplicateLine, $"Dịch vụ '{code}' bị lặp trong bảng giá.");
            if (line.UnitPrice < 0 || line.UnitPrice > 9999999999999999.99m || decimal.Round(line.UnitPrice, 2) != line.UnitPrice
                || line.MinQty < 0 || line.MinQty > 999999999999999.999m || decimal.Round(line.MinQty, 3) != line.MinQty
                || line.Note?.Length > 1000)
            {
                throw new DomainException(SysErrorCode.SYS_VALIDATION, "Đơn giá và sản lượng tối thiểu không được âm; tối đa 2/3 chữ số lẻ.");
            }

            normalized.Add(line with { ServiceCode = code, Uom = line.Uom?.Trim(), Note = line.Note?.Trim() });
        }

        if (normalized.Count == 0)
            return normalized;

        // Share-lock referenced catalog services so UoM cannot change mid-transaction.
        await db.QueryAsync<Guid>(
            "SELECT id FROM pricing.service WHERE code = ANY(@codes) ORDER BY id FOR SHARE",
            new { codes = seen.ToArray() },
            ct);

        var catalogItems = await catalog.ByCodesAsync(seen, ct);
        foreach (var line in normalized)
        {
            var hasSvc = catalogItems.TryGetValue(line.ServiceCode!, out var svc);
            PricingErrorCode? lineErr = !hasSvc || !svc!.Active
                ? PricingErrorCode.ServiceInactive
                : !string.Equals(line.Uom, svc.Uom, StringComparison.Ordinal)
                    ? PricingErrorCode.LineUomMismatch
                    : scope != "GLOBAL" && !string.Equals(svc.GroupCode, serviceType, StringComparison.Ordinal)
                        ? PricingErrorCode.ServiceNotInGroup
                        : null;

            if (lineErr is not null)
            {
                throw new DomainException(
                    lineErr,
                    $"Dịch vụ '{line.ServiceCode}' không hợp lệ: kiểm tra trạng thái hoạt động, nhóm dịch vụ và đơn vị tính.",
                    new Dictionary<string, object?> { ["serviceCode"] = line.ServiceCode });
            }
        }

        return normalized;
    }

    private async Task InsertLinesAsync(Guid priceListId, IReadOnlyList<LineInput> lines, CancellationToken ct)
    {
        foreach (var line in lines)
        {
            await db.ExecuteAsync(@"
                INSERT INTO pricing.price_list_line(
                    id, price_list_id, service_code, unit_price, uom, min_qty, note, service_name_snapshot)
                VALUES(
                    @id, @priceListId, @ServiceCode, @UnitPrice, @Uom, @MinQty, @Note,
                    (SELECT name FROM pricing.service WHERE code = @ServiceCode))",
                new
                {
                    id = Guid.CreateVersion7(),
                    priceListId,
                    line.ServiceCode,
                    line.UnitPrice,
                    line.Uom,
                    line.MinQty,
                    line.Note,
                },
                ct);
        }
    }

    private async Task<bool> CanReadAsync(
        string scope,
        string status,
        Guid? ownerDepartmentId,
        Guid? documentId,
        ICurrentUser user,
        Guid? restrictedDept,
        CancellationToken ct)
    {
        if (StandardScopes.Contains(scope))
        {
            if (PublishedStatuses.Contains(status) || HasManageStandard(user))
                return true;
            if (ownerDepartmentId is not null && restrictedDept is not null && ownerDepartmentId == restrictedDept)
                return true;
            if (status == "SUBMITTED")
            {
                if (restrictedDept is null)
                    return true;
                if (documentId is { } id)
                {
                    var progress = await workflow.ProgressOfAsync("PRICE_LIST", id, ct);
                    if (progress?.CurrentAssignees.Contains(user.Id) == true)
                        return true;
                }
            }
            return false;
        }

        return restrictedDept is null
            || ownerDepartmentId is null
            || ownerDepartmentId == restrictedDept;
    }

    private async Task EnsureCanReadAsync(PriceListHeaderRow row, CancellationToken ct)
    {
        var user = users.Current();
        var restrictedDept = await RestrictedDepartmentAsync(user, ct);
        if (!await CanReadAsync(row.Scope, row.Status, row.OwnerDepartmentId, row.Id, user, restrictedDept, ct))
        {
            var message = StandardScopes.Contains(row.Scope)
                ? "Bạn không có quyền xem bản nháp bảng giá chuẩn chưa được công bố."
                : "Bạn không có quyền xem bảng giá của phòng ban khác.";
            throw new DomainException(SysErrorCode.SYS_FORBIDDEN, message);
        }
    }

    private async Task EnsureDepartmentAndScopePermissionAsync(PriceListHeaderRow row, ICurrentUser user, CancellationToken ct)
    {
        if (StandardScopes.Contains(row.Scope))
        {
            if (!HasManageStandard(user))
                throw new DomainException(SysErrorCode.SYS_FORBIDDEN, "Bạn không có quyền quản lý bảng giá chuẩn (GLOBAL/SERVICE_GROUP).");
            return;
        }

        var restrictedDept = await RestrictedDepartmentAsync(user, ct);
        if (restrictedDept is not null
            && row.OwnerDepartmentId is not null
            && row.OwnerDepartmentId != restrictedDept)
        {
            throw new DomainException(SysErrorCode.SYS_FORBIDDEN, "Chỉ nhân viên cùng phòng ban mới được thao tác bảng giá này.");
        }
    }

    private async Task EnsureCanEditAsync(PriceListHeaderRow row, long? expectedVersion, ICurrentUser user, CancellationToken ct)
    {
        await EnsureDepartmentAndScopePermissionAsync(row, user, ct);

        if (row.UsedInBilling)
            throw new DomainException(PricingErrorCode.UsedInBilling, "Bảng giá đã dùng lập bảng thanh toán, không được chỉnh sửa.");
        if (row.Status != "DRAFT")
            throw new DomainException(PricingErrorCode.NotEditable, "Chỉ được chỉnh sửa bảng giá ở trạng thái DRAFT.");

        if (expectedVersion is { } expected && row.Version != expected)
            throw new DomainException(SysErrorCode.SYS_CONCURRENT_MODIFICATION, "Bảng giá đã bị thay đổi bởi người khác, vui lòng tải lại.");
    }

    private static bool HasManageStandard(ICurrentUser user) =>
        user.IsSystem || user.Permissions.Contains(Permission.PRICING_MANAGE_STANDARD) || user.Roles.Contains("ADMIN");

    private Task<Guid?> RestrictedDepartmentAsync(ICurrentUser user, CancellationToken ct) =>
        scopes.DepartmentFilterAsync(user, ct);

    private async Task<IReadOnlyList<string>> ComputeAllowedActionsAsync(PriceListHeaderRow row, ICurrentUser user, CancellationToken ct)
    {
        var actions = new List<string>();
        var editableOwner = StandardScopes.Contains(row.Scope)
            ? HasManageStandard(user)
            : (await RestrictedDepartmentAsync(user, ct) is not { } dept || row.OwnerDepartmentId is null || row.OwnerDepartmentId == dept);

        if (!editableOwner)
            return actions;

        var canCreate = user.Permissions.Contains(Permission.PRICE_LIST_CREATE);
        var canSubmit = user.Permissions.Contains(Permission.PRICE_LIST_SUBMIT);

        if (row.Status == "DRAFT" && !row.UsedInBilling)
        {
            if (canCreate)
            {
                actions.Add("UPDATE");
                if (row.WorkflowInstanceId is null && row.RevisionNumber == 0)
                    actions.Add("CANCEL");
            }
            if (canSubmit)
                actions.Add("SUBMIT");
        }
        else if (row.Status == "REJECTED" && canCreate)
        {
            actions.Add("REVISE");
        }
        else if (row.Status is "APPROVED" or "EFFECTIVE" && row.SupersededById is null && canCreate)
        {
            var hasNewerActive = await db.QuerySingleOrDefaultAsync<int?>(@"
                SELECT 1
                FROM pricing.price_list
                WHERE scope = @Scope
                  AND scope_key = COALESCE(@ScopeId, '00000000-0000-0000-0000-000000000000'::uuid)
                  AND service_type = @ServiceType
                  AND list_version > @ListVersion
                  AND status <> 'CANCELLED'
                LIMIT 1",
                new { row.Scope, row.ScopeId, row.ServiceType, row.ListVersion },
                ct);
            if (hasNewerActive is null)
                actions.Add("NEW_VERSION");
        }

        return actions;
    }
}
