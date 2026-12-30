using Dapper;
using NodaTime;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Web;

namespace PortFlow.Billing;

public sealed class BillingStore(DbSession session)
{
    private const string SheetColumns = """
        id AS "Id", number AS "Number", kind AS "Kind", adjustment_effect AS "AdjustmentEffect",
        adjusts_sheet_id AS "AdjustsSheetId", contract_id AS "ContractId", customer_id AS "CustomerId",
        period_id AS "PeriodId", period_from AS "PeriodFrom", period_to AS "PeriodTo",
        volume_lock_seq AS "VolumeLockSeq", currency AS "Currency", status AS "Status",
        subtotal AS "Subtotal", tax_total AS "TaxTotal", grand_total AS "GrandTotal",
        workflow_instance_id AS "WorkflowInstanceId", signing_session_id AS "SigningSessionId",
        signed_file_id AS "SignedFileId", version AS "Version", created_by AS "CreatedBy", reconciled_by AS "ReconciledBy"
        """;

    private const string LineColumns = """
        id AS "Id", sheet_id AS "SheetId", line_no AS "LineNo", service_code AS "ServiceCode",
        service_name_snapshot AS "ServiceNameSnapshot", uom_snapshot AS "UomSnapshot",
        segment_from AS "SegmentFrom", segment_to AS "SegmentTo",
        actual_quantity AS "ActualQuantity", billed_quantity AS "BilledQuantity",
        unit_price_snapshot AS "UnitPriceSnapshot", price_list_id AS "PriceListId",
        price_list_version AS "PriceListVersion", auto_amount AS "AutoAmount",
        manual_delta AS "ManualDelta", manual_reason AS "ManualReason", amount AS "Amount",
        tax_rate_snapshot AS "TaxRateSnapshot", tax_amount AS "TaxAmount",
        mandatory AS "Mandatory", adjusts_line_id AS "AdjustsLineId"
        """;

    private CommandDefinition Command(string sql, object? parameters = null, CancellationToken ct = default) =>
        new(sql, parameters, transaction: session.Transaction, cancellationToken: ct);

    public async Task<SheetRow?> FindAsync(Guid id, CancellationToken ct) =>
        await (await session.OpenAsync(ct)).QuerySingleOrDefaultAsync<SheetRow>(
            Command($"SELECT {SheetColumns} FROM billing.payment_sheet WHERE id=@id", new { id }, ct));

    public async Task<SheetRow> LockAsync(Guid id, CancellationToken ct)
    {
        var sheet = await FindAsync(id, ct) ?? throw new PortFlow.Shared.Domain.DomainException(BillingError.NotFound);
        if (sheet.AdjustsSheetId is { } parent)
            await (await session.OpenAsync(ct)).ExecuteAsync(Command("SELECT id FROM billing.payment_sheet WHERE id=@parent FOR UPDATE", new { parent }, ct));
        return (await (await session.OpenAsync(ct)).QuerySingleOrDefaultAsync<SheetRow>(Command(
            $"SELECT {SheetColumns} FROM billing.payment_sheet WHERE id=@id FOR UPDATE", new { id }, ct)))
            ?? throw new PortFlow.Shared.Domain.DomainException(BillingError.NotFound);
    }

    public async Task SaveAsync(SheetRow sheet, Guid actor, CancellationToken ct)
    {
        await (await session.OpenAsync(ct)).ExecuteAsync(Command("""
            UPDATE billing.payment_sheet SET status=@Status, subtotal=@Subtotal,tax_total=@TaxTotal,grand_total=@GrandTotal,volume_lock_seq=@VolumeLockSeq,
                workflow_instance_id=@WorkflowInstanceId,signing_session_id=@SigningSessionId,signed_file_id=@SignedFileId,
                reconciled_by=@ReconciledBy,reconciled_at=CASE WHEN @ReconciledBy IS NULL THEN NULL ELSE coalesce(reconciled_at,now()) END,
                issued_by=CASE WHEN @Status='ISSUED' THEN @actor ELSE issued_by END,
                issued_at=CASE WHEN @Status='ISSUED' THEN coalesce(issued_at,now()) ELSE issued_at END,
                version=version+1,updated_by=@actor,updated_at=now() WHERE id=@Id
            """, new { sheet.Id, sheet.Status, sheet.Subtotal, sheet.TaxTotal, sheet.GrandTotal,
                sheet.WorkflowInstanceId, sheet.SigningSessionId, sheet.SignedFileId, sheet.ReconciledBy, sheet.VolumeLockSeq, actor }, ct));
        sheet.Version++;
    }

    public async Task SaveLineAsync(LineRow line, CancellationToken ct) =>
        await (await session.OpenAsync(ct)).ExecuteAsync(Command("""
            UPDATE billing.payment_sheet_line SET manual_delta=@ManualDelta, manual_reason=@ManualReason,
                amount=@Amount,tax_amount=@TaxAmount WHERE id=@Id AND sheet_id=@SheetId
            """, line, ct));

    public async Task ReplaceLinesAsync(Guid sheetId, IReadOnlyList<LineRow> lines, CancellationToken ct)
    {
        await (await session.OpenAsync(ct)).ExecuteAsync(Command(
            "DELETE FROM billing.payment_sheet_line WHERE sheet_id=@sheetId", new { sheetId }, ct));
        foreach (var line in lines) { line.SheetId = sheetId; await InsertLineAsync(line, ct); }
    }

    public async Task<PendingCorrection?> PendingCorrectionAsync(Guid id, CancellationToken ct)
    {
        var row = await (await session.OpenAsync(ct)).QuerySingleOrDefaultAsync<PendingCorrectionRow>(Command("""
            SELECT action AS "Action", note AS "Note",
                   actor_name_snapshot AS "ActorName", occurred_at AS "OccurredAt"
            FROM audit.audit_entry
            WHERE root_type='PAYMENT_SHEET' AND root_id=@id
              AND action IN ('SOURCE_CORRECTION_REQUESTED','RECALCULATED')
            ORDER BY id DESC LIMIT 1
            """, new { id }, ct));
        return row is { Action: "SOURCE_CORRECTION_REQUESTED" }
            ? new PendingCorrection(row.Note ?? "", row.ActorName, row.OccurredAt)
            : null;
    }

    public async Task<string?> UserNameAsync(Guid? userId, CancellationToken ct) =>
        userId is null
            ? null
            : await (await session.OpenAsync(ct)).QuerySingleOrDefaultAsync<string?>(
                Command("SELECT full_name FROM identity.app_user WHERE id=@userId", new { userId }, ct));

    public async Task<(string ApproverName, DateTimeOffset ApprovedAt)?> ChiefAccountantApprovalAsync(Guid sheetId, CancellationToken ct)
    {
        var row = await (await session.OpenAsync(ct)).QuerySingleOrDefaultAsync<ChiefApprovalRow>(Command("""
            SELECT COALESCE(u.full_name, 'Kế toán trưởng') AS "ApproverName",
                   s.completed_at AS "ApprovedAt"
            FROM workflow.workflow_instance wi
            JOIN workflow.step_instance s ON s.instance_id = wi.id AND s.round = wi.round
            LEFT JOIN identity.app_user u ON u.id = s.acted_by
            WHERE wi.document_type = 'PAYMENT_SHEET'
              AND wi.document_id = @sheetId
              AND s.step_order = 1
              AND s.status = 'COMPLETED'
              AND s.decision = 'APPROVED'
            ORDER BY wi.submitted_at DESC, s.completed_at DESC
            LIMIT 1
            """, new { sheetId }, ct));
        return row is null ? null : (row.ApproverName, row.ApprovedAt.ToDateTimeOffset());
    }

    private sealed class ChiefApprovalRow
    {
        public string ApproverName { get; set; } = "";
        public Instant ApprovedAt { get; set; }
    }

    public async Task<bool> CorrectionPendingAsync(Guid id, CancellationToken ct) =>
        await PendingCorrectionAsync(id, ct) is not null;

    private sealed class PendingCorrectionRow
    {
        public string Action { get; set; } = "";
        public string? Note { get; set; }
        public string? ActorName { get; set; }
        public Instant OccurredAt { get; set; }
    }

    public async Task<decimal> ReservedCreditAsync(Guid originalLineId, Guid excludeSheet, CancellationToken ct) =>
        await (await session.OpenAsync(ct)).ExecuteScalarAsync<decimal>(Command("""
            SELECT coalesce(sum(l.amount+l.tax_amount),0) FROM billing.payment_sheet_line l
            JOIN billing.payment_sheet s ON s.id=l.sheet_id
            WHERE l.adjusts_line_id=@originalLineId AND s.adjustment_effect='CREDIT'
                AND s.status<>'REJECTED' AND s.id<>@excludeSheet
            """, new { originalLineId, excludeSheet }, ct));

    public async Task<Guid?> DepartmentAsync(Guid id, CancellationToken ct) =>
        await (await session.OpenAsync(ct)).QuerySingleOrDefaultAsync<Guid?>(Command("""
            SELECT u.department_id FROM billing.payment_sheet s JOIN identity.app_user u ON u.id=s.created_by WHERE s.id=@id
            """, new { id }, ct));

    public async Task<string?> CustomerNameAsync(Guid id, CancellationToken ct) =>
        await (await session.OpenAsync(ct)).QuerySingleOrDefaultAsync<string>(Command(
            "SELECT name FROM customer.customer WHERE id=@id", new { id }, ct));

    public async Task<IReadOnlyList<LineRow>> LinesAsync(Guid sheetId, CancellationToken ct) =>
        (await (await session.OpenAsync(ct)).QueryAsync<LineRow>(
            Command($"SELECT {LineColumns} FROM billing.payment_sheet_line WHERE sheet_id=@sheetId ORDER BY line_no",
                new { sheetId }, ct))).AsList();

    public async Task<LineRow?> LineAsync(Guid id, CancellationToken ct) =>
        await (await session.OpenAsync(ct)).QuerySingleOrDefaultAsync<LineRow>(
            Command($"SELECT {LineColumns} FROM billing.payment_sheet_line WHERE id=@id", new { id }, ct));

    public async Task<PageResponse<SheetRow>> ListAsync(string? status, int page, int size, CancellationToken ct, string? q = null)
    {
        var connection = await session.OpenAsync(ct);
        var normalizedQ = string.IsNullOrWhiteSpace(q) ? null : $"%{q.Trim()}%";
        var filter = "WHERE (@status IS NULL OR status=@status) AND (@q IS NULL OR number ILIKE @q)";
        var args = new { status, q = normalizedQ, limit = size, offset = page * size };
        var count = await connection.ExecuteScalarAsync<long>(Command(
            $"SELECT count(*) FROM billing.payment_sheet {filter}", args, ct));
        var rows = (await connection.QueryAsync<SheetRow>(Command(
            $"SELECT {SheetColumns} FROM billing.payment_sheet {filter} ORDER BY created_at DESC LIMIT @limit OFFSET @offset",
            args, ct))).AsList();
        return new PageResponse<SheetRow>(rows, count, page, size);
    }

    public async Task<string> NextNumberAsync(string kind, DateOnly periodFrom, CancellationToken ct)
    {
        var ym = periodFrom.ToString("yyyyMM");
        var seq = await (await session.OpenAsync(ct)).ExecuteScalarAsync<long>(Command("""
            INSERT INTO billing.sheet_number_counter(kind,year_month,last_seq) VALUES(@kind,@ym,1)
            ON CONFLICT(kind,year_month) DO UPDATE SET last_seq=billing.sheet_number_counter.last_seq+1
            RETURNING last_seq
            """, new { kind, ym }, ct));
        return $"{(kind == "ORIGINAL" ? "PS" : "PSA")}-{ym}-{seq:00000}";
    }

    public async Task InsertAsync(SheetRow sheet, Guid actor, CancellationToken ct) =>
        await (await session.OpenAsync(ct)).ExecuteAsync(Command("""
            INSERT INTO billing.payment_sheet
            (id,number,kind,adjustment_effect,adjusts_sheet_id,contract_id,customer_id,period_id,
             period_from,period_to,volume_lock_seq,currency,status,subtotal,tax_total,grand_total,
             created_by,updated_by)
            VALUES (@Id,@Number,@Kind,@AdjustmentEffect,@AdjustsSheetId,@ContractId,@CustomerId,@PeriodId,
                    @PeriodFrom,@PeriodTo,@VolumeLockSeq,@Currency,@Status,@Subtotal,@TaxTotal,@GrandTotal,
                    @actor,@actor)
            """, new
        {
            sheet.Id, sheet.Number, sheet.Kind, sheet.AdjustmentEffect, sheet.AdjustsSheetId,
            sheet.ContractId, sheet.CustomerId, sheet.PeriodId, sheet.PeriodFrom, sheet.PeriodTo,
            sheet.VolumeLockSeq, sheet.Currency, sheet.Status, sheet.Subtotal, sheet.TaxTotal,
            sheet.GrandTotal, actor
        }, ct));

    public async Task InsertLineAsync(LineRow line, CancellationToken ct) =>
        await (await session.OpenAsync(ct)).ExecuteAsync(Command("""
            INSERT INTO billing.payment_sheet_line
            (id,sheet_id,line_no,service_code,service_name_snapshot,uom_snapshot,segment_from,segment_to,
             actual_quantity,billed_quantity,unit_price_snapshot,price_list_id,price_list_version,
             auto_amount,manual_delta,manual_reason,amount,tax_rate_snapshot,tax_amount,mandatory,adjusts_line_id)
            VALUES (@Id,@SheetId,@LineNo,@ServiceCode,@ServiceNameSnapshot,@UomSnapshot,@SegmentFrom,@SegmentTo,
                    @ActualQuantity,@BilledQuantity,@UnitPriceSnapshot,@PriceListId,@PriceListVersion,
                    @AutoAmount,@ManualDelta,@ManualReason,@Amount,@TaxRateSnapshot,@TaxAmount,@Mandatory,@AdjustsLineId)
            """, line, ct));

    public async Task<IReadOnlyList<BillingContractService>> ContractServicesAsync(Guid contractId, CancellationToken ct) =>
        (await (await session.OpenAsync(ct)).QueryAsync<BillingContractService>(Command("""
            SELECT service_code AS "Code", mandatory AS "Mandatory", valid_from AS "ValidFrom"
            FROM contract.contract_service WHERE contract_id=@contractId ORDER BY service_code
            """, new { contractId }, ct))).AsList();

    public async Task<VolumePeriodSource?> VolumePeriodAsync(Guid id, CancellationToken ct) =>
        await (await session.OpenAsync(ct)).QuerySingleOrDefaultAsync<VolumePeriodSource>(Command("""
            SELECT contract_id AS "ContractId", period_from AS "PeriodFrom",
                   period_to AS "PeriodTo", status AS "Status", lock_seq AS "LockSeq"
            FROM volume.volume_period WHERE id=@id
            """, new { id }, ct));

    public async Task<IReadOnlyList<VolumeSource>> VolumesAsync(Guid periodId, CancellationToken ct) =>
        (await (await session.OpenAsync(ct)).QueryAsync<VolumeSource>(Command("""
            SELECT r.service_code AS "ServiceCode", p.period_from AS "SegmentFrom",
                   p.period_to AS "SegmentTo", sum(r.quantity) AS "Quantity"
            FROM volume.volume_record r
            JOIN volume.volume_period p ON p.id=r.period_id
            WHERE r.period_id=@periodId AND p.status='LOCKED' AND r.status='CONFIRMED' AND r.record_kind <> 'REQUEST'
            GROUP BY r.service_code,p.period_from,p.period_to
            ORDER BY r.service_code
            """, new { periodId }, ct))).AsList();

    public async Task<ContractSource?> ContractAsync(Guid id, CancellationToken ct) =>
        await (await session.OpenAsync(ct)).QuerySingleOrDefaultAsync<ContractSource>(Command("""
            SELECT id AS "Id", number AS "Number", customer_id AS "CustomerId", status AS "Status",
                   effective_from AS "EffectiveFrom", effective_to AS "EffectiveTo", currency AS "Currency"
            FROM contract.contract WHERE id=@id FOR SHARE
            """, new { id }, ct));

    public async Task<PriceSource?> PriceAsync(Guid priceListId, string serviceCode, DateOnly from, DateOnly to,
        Guid contractId, Guid customerId, string currency, CancellationToken ct) =>
        await (await session.OpenAsync(ct)).QuerySingleOrDefaultAsync<PriceSource>(Command("""
            SELECT p.id AS "PriceListId", p.list_version AS "Version", l.unit_price AS "UnitPrice",
                   l.uom AS "Uom", s.name AS "ServiceName", s.default_tax_rate AS "TaxRate",
                   cs.mandatory AS "Mandatory"
            FROM pricing.price_list p
            JOIN pricing.price_list_line l ON l.price_list_id=p.id
            JOIN pricing.service s ON s.code=l.service_code
            JOIN pricing.service_group sg ON sg.id=s.group_id
            JOIN contract.contract_service cs ON cs.contract_id=@contractId AND cs.service_code=l.service_code
            WHERE p.id=@priceListId AND l.service_code=@serviceCode
              AND p.status IN ('EFFECTIVE','SUPERSEDED','EXPIRED')
              AND p.currency=@currency AND p.valid_from<=@from AND (p.valid_to IS NULL OR p.valid_to>=@to)
              AND (p.scope='GLOBAL' OR (p.scope='CONTRACT' AND p.scope_id=@contractId)
                   OR (p.scope='CUSTOMER' AND p.scope_id=@customerId)
                   OR (p.scope='SERVICE_GROUP' AND p.scope_id=sg.id))
              AND (cs.valid_from IS NULL OR cs.valid_from<=@from)
            """, new { priceListId, serviceCode, from, to, contractId, customerId, currency }, ct));

    public async Task MarkPriceUsedAsync(Guid priceListId, DateOnly billedThrough, CancellationToken ct) =>
        await (await session.OpenAsync(ct)).ExecuteAsync(Command("""
            UPDATE pricing.price_list SET used_in_billing=true,
                billed_through=GREATEST(coalesce(billed_through,@billedThrough),@billedThrough)
            WHERE id=@priceListId
            """, new { priceListId, billedThrough }, ct));

}

public sealed class ContractSource
{
    public string Number { get; set; } = "";
    public Guid Id { get; set; }
    public Guid CustomerId { get; set; }
    public string Status { get; set; } = "";
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly EffectiveTo { get; set; }
    public string Currency { get; set; } = "";
}

public sealed class PriceSource
{
    public Guid PriceListId { get; set; }
    public int Version { get; set; }
    public decimal UnitPrice { get; set; }
    public string Uom { get; set; } = "";
    public string ServiceName { get; set; } = "";
    public decimal TaxRate { get; set; }
    public bool Mandatory { get; set; }
}

public sealed class VolumePeriodSource
{
    public Guid ContractId { get; set; }
    public DateOnly PeriodFrom { get; set; }
    public DateOnly PeriodTo { get; set; }
    public string Status { get; set; } = "";
    public int LockSeq { get; set; }
}

public sealed class VolumeSource
{
    public string ServiceCode { get; set; } = "";
    public DateOnly SegmentFrom { get; set; }
    public DateOnly SegmentTo { get; set; }
    public decimal Quantity { get; set; }
}

public sealed class BillingContractService
{
    public string Code { get; set; } = "";
    public bool Mandatory { get; set; }
    public DateOnly? ValidFrom { get; set; }
}
