using PortFlow.Shared.Domain;
using PortFlow.Shared.Audit;

namespace PortFlow.Volume;

public enum PeriodStatus { OPEN, LOCKED, REOPENED }
public enum VolumeRecordStatus { PENDING_RECONCILE, CONFIRMED }
public enum VolumeRecordSource { MANUAL, IMPORT, API }
public enum VolumeRecordKind { REQUEST, ACTUAL }

[Audited("VOLUME_PERIOD")]
public sealed class VolumePeriod : AggregateRoot<Guid>
{
    private VolumePeriod() { }
    public VolumePeriod(Guid id, Guid contractId, Guid customerId, DateOnly from, DateOnly to, Guid? actor)
    {
        if (from > to) throw VolumeErrors.Invalid("period_from must be <= period_to");
        Id = id; ContractId = contractId; CustomerId = customerId; PeriodFrom = from; PeriodTo = to;
        Status = PeriodStatus.OPEN; CreatedBy = actor;
    }
    public Guid ContractId { get; private set; }
    public Guid CustomerId { get; private set; }
    public DateOnly PeriodFrom { get; private set; }
    public DateOnly PeriodTo { get; private set; }
    public PeriodStatus Status { get; private set; }
    public int LockSeq { get; private set; }
    public DateTimeOffset? LockedAt { get; private set; }
    public Guid? LockedBy { get; private set; }
    public string? LockedByName { get; private set; }
    public Guid? SignedBy { get; private set; }
    public string? SignedByName { get; private set; }
    public DateTimeOffset? SignedAt { get; private set; }
    public string? SignatureHash { get; private set; }
    public int ReopenCount { get; private set; }
    public string? LastReopenReason { get; private set; }
    public Guid? CreatedBy { get; private set; }
    public ICollection<VolumeRecord> Records { get; private set; } = new List<VolumeRecord>();
    public ICollection<BillingHold> Holds { get; private set; } = new List<BillingHold>();
    public bool CanEdit => Status is PeriodStatus.OPEN or PeriodStatus.REOPENED;
    public void Lock(Guid actor, DateTimeOffset now, bool hasPending, string? actorName = null, string? signatureHash = null)
    {
        if (!CanEdit) throw VolumeErrors.Exception(VolumeErrors.InvalidTransition, "Cannot lock a period that is not OPEN or REOPENED");
        if (hasPending) throw VolumeErrors.Exception(VolumeErrors.PendingRecords);
        Status = PeriodStatus.LOCKED; LockSeq++; LockedAt = now; LockedBy = actor; LockedByName = actorName;
        if (!string.IsNullOrWhiteSpace(actorName) && !string.IsNullOrWhiteSpace(signatureHash))
        {
            SignedBy = actor;
            SignedByName = actorName;
            SignedAt = now;
            SignatureHash = signatureHash;
        }
    }
    public void RecordSignature(Guid actor, string actorName, DateTimeOffset now, string signatureHash)
    {
        SignedBy = actor;
        SignedByName = actorName;
        SignedAt = now;
        SignatureHash = signatureHash;
    }
    public void ClearSignature()
    {
        SignedBy = null;
        SignedByName = null;
        SignedAt = null;
        SignatureHash = null;
    }
    public void Reopen(Guid actor, string reason, bool hasHold)
    {
        if (Status != PeriodStatus.LOCKED) throw VolumeErrors.Exception(VolumeErrors.InvalidTransition, "Only a LOCKED period can be reopened");
        if (hasHold) throw VolumeErrors.Exception(VolumeErrors.PeriodHeld);
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length < 10)
            throw VolumeErrors.Exception(VolumeErrors.ReopenReasonRequired);
        reason = reason.Trim();
        Status = PeriodStatus.REOPENED; ReopenCount++; LastReopenReason = reason;
        ClearSignature();
    }
}

[Audited("VOLUME_RECORD"), AuditRoot("VOLUME_PERIOD", nameof(PeriodId))]
public sealed class VolumeRecord
{
    private static readonly HashSet<string> IntegerUoms = new(StringComparer.OrdinalIgnoreCase)
    {
        "CONT20", "CONT40", "CONT45", "TEU", "TRIP", "SET"
    };

    public static bool RequiresIntegerQuantity(string? uom) =>
        !string.IsNullOrWhiteSpace(uom) && IntegerUoms.Contains(uom.Trim());

    private static void ValidateQuantities(string uom, decimal quantity, decimal? customerReportedQuantity)
    {
        if (quantity <= 0 || decimal.Round(quantity, 3) != quantity)
            throw VolumeErrors.Invalid("Quantity must be positive with at most 3 decimal places");
        if (RequiresIntegerQuantity(uom) && decimal.Truncate(quantity) != quantity)
            throw VolumeErrors.Invalid($"Dịch vụ có đơn vị tính {uom} bắt buộc nhập số nguyên dương (1, 2, 3...), không được nhập số thập phân.");
        if (customerReportedQuantity is < 0 || (customerReportedQuantity is { } crq && decimal.Round(crq, 3) != crq))
            throw VolumeErrors.Invalid("Customer reported quantity must be non-negative with at most 3 decimal places");
        if (customerReportedQuantity is { } crqInt && RequiresIntegerQuantity(uom) && decimal.Truncate(crqInt) != crqInt)
            throw VolumeErrors.Invalid($"Sản lượng khách hàng báo cho đơn vị tính {uom} bắt buộc là số nguyên.");
    }

    private VolumeRecord() { }
    public VolumeRecord(Guid id, Guid periodId, string serviceCode, DateOnly occurredOn, decimal quantity,
        string uom, VolumeRecordSource source, Guid? importBatchId, string? reference, VolumeRecordStatus status, string? note,
        VolumeRecordKind recordKind = VolumeRecordKind.ACTUAL, Guid? parentRecordId = null,
        Guid? createdBy = null, string? createdByName = null,
        decimal? customerReportedQuantity = null, Guid? confirmedBy = null, string? confirmedByName = null, DateTimeOffset? confirmedAt = null)
    {
        if (string.IsNullOrWhiteSpace(serviceCode)) throw VolumeErrors.Invalid("Service code is required");
        if (string.IsNullOrWhiteSpace(uom)) throw VolumeErrors.Invalid("UOM is required");
        ValidateQuantities(uom, quantity, customerReportedQuantity);
        if (recordKind == VolumeRecordKind.REQUEST && parentRecordId is not null)
            throw VolumeErrors.Invalid("Request record cannot link to a parent record");
        Id = id; PeriodId = periodId; ServiceCode = serviceCode; OccurredOn = occurredOn; Quantity = quantity;
        CustomerReportedQuantity = customerReportedQuantity;
        Uom = uom; Source = source; ImportBatchId = importBatchId; Reference = reference; Status = status; Note = note;
        RecordKind = recordKind; ParentRecordId = parentRecordId;
        CreatedBy = createdBy; CreatedByName = createdByName; CreatedAt = DateTimeOffset.UtcNow;
        ConfirmedBy = confirmedBy; ConfirmedByName = confirmedByName; ConfirmedAt = confirmedAt;
    }
    public Guid Id { get; private set; }
    public Guid PeriodId { get; private set; }
    public string ServiceCode { get; private set; } = "";
    public DateOnly OccurredOn { get; private set; }
    public decimal Quantity { get; private set; }
    public decimal? CustomerReportedQuantity { get; private set; }
    public string Uom { get; private set; } = "";
    public VolumeRecordSource Source { get; private set; }
    public Guid? ImportBatchId { get; private set; }
    public string? Reference { get; private set; }
    public VolumeRecordStatus Status { get; private set; }
    public string? Note { get; private set; }
    public VolumeRecordKind RecordKind { get; private set; } = VolumeRecordKind.ACTUAL;
    public Guid? ParentRecordId { get; private set; }
    public Guid? CreatedBy { get; private set; }
    public string? CreatedByName { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; } = DateTimeOffset.UtcNow;
    public Guid? ReconciledBy { get; private set; }
    public string? ReconciledByName { get; private set; }
    public DateTimeOffset? ReconciledAt { get; private set; }
    public string? ReconcileNote { get; private set; }
    public Guid? ConfirmedBy { get; private set; }
    public string? ConfirmedByName { get; private set; }
    public DateTimeOffset? ConfirmedAt { get; private set; }
    [AuditIgnore]
    public long Version { get; private set; }
    public void Confirm(Guid? actor = null, string? actorName = null, string? reconcileNote = null)
    {
        Status = VolumeRecordStatus.CONFIRMED;
        var now = DateTimeOffset.UtcNow;
        if (actor is not null)
        {
            ReconciledBy = actor;
            ConfirmedBy = actor;
        }
        if (!string.IsNullOrWhiteSpace(actorName))
        {
            ReconciledByName = actorName;
            ConfirmedByName = actorName;
        }
        ReconciledAt = now;
        ConfirmedAt = now;
        if (!string.IsNullOrWhiteSpace(reconcileNote)) ReconcileNote = reconcileNote.Trim();
    }
    public void Update(string serviceCode, DateOnly occurredOn, decimal quantity, string uom, VolumeRecordStatus status, string? note,
        decimal? customerReportedQuantity = null)
    {
        if (string.IsNullOrWhiteSpace(serviceCode)) throw VolumeErrors.Invalid("Service code is required");
        if (string.IsNullOrWhiteSpace(uom)) throw VolumeErrors.Invalid("UOM is required");
        ValidateQuantities(uom, quantity, customerReportedQuantity);
        var dataChanged = !string.Equals(ServiceCode, serviceCode, StringComparison.Ordinal)
            || OccurredOn != occurredOn
            || Quantity != quantity
            || CustomerReportedQuantity != customerReportedQuantity
            || !string.Equals(Uom, uom, StringComparison.Ordinal);
        ServiceCode = serviceCode;
        OccurredOn = occurredOn;
        Quantity = quantity;
        CustomerReportedQuantity = customerReportedQuantity;
        Uom = uom;
        Note = note;
        if (dataChanged && status == VolumeRecordStatus.CONFIRMED && Status == VolumeRecordStatus.CONFIRMED)
        {
            Status = VolumeRecordStatus.PENDING_RECONCILE;
            ReconciledBy = null;
            ReconciledByName = null;
            ReconciledAt = null;
            ReconcileNote = null;
            ConfirmedBy = null;
            ConfirmedByName = null;
            ConfirmedAt = null;
        }
        else
        {
            Status = status;
        }
    }
}

public sealed class BillingHold
{
    private BillingHold() { }
    public BillingHold(Guid id, Guid periodId, Guid sheetId, int lockSeq) { Id=id; PeriodId=periodId; SheetId=sheetId; LockSeq=lockSeq; AcquiredAt=DateTimeOffset.UtcNow; }
    public Guid Id { get; private set; } public Guid PeriodId { get; private set; } public Guid SheetId { get; private set; }
    public int LockSeq { get; private set; } public DateTimeOffset AcquiredAt { get; private set; } public DateTimeOffset? ReleasedAt { get; private set; }
    public void Release() => ReleasedAt = DateTimeOffset.UtcNow;
}

public enum VolumeImportStatus { VALIDATED, COMMITTED, FAILED, DISCARDED }

public sealed class VolumeImportBatch
{
    private VolumeImportBatch() { }

    public VolumeImportBatch(Guid id, Guid periodId, string fileName, string sha256, Guid? actorId,
        int totalRows, int errorRows, string errors, string? stagedRows)
    {
        Id = id;
        PeriodId = periodId;
        FileName = fileName;
        Sha256 = sha256;
        CreatedBy = actorId;
        TotalRows = totalRows;
        ErrorRows = errorRows;
        Errors = errors;
        StagedRows = stagedRows;
        Status = errorRows == 0 ? VolumeImportStatus.VALIDATED : VolumeImportStatus.FAILED;
        CreatedAt = DateTimeOffset.UtcNow;
    }

    public Guid Id { get; private set; }
    public Guid PeriodId { get; private set; }
    public string FileName { get; private set; } = "";
    public string Sha256 { get; private set; } = "";
    public string? StorageKey { get; private set; }
    public VolumeImportStatus Status { get; private set; }
    public int TotalRows { get; private set; }
    public int ErrorRows { get; private set; }
    public string Errors { get; private set; } = "[]";
    public string? StagedRows { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public Guid? CreatedBy { get; private set; }
    public DateTimeOffset? CommittedAt { get; private set; }

    public void Commit(DateTimeOffset now)
    {
        if (Status != VolumeImportStatus.VALIDATED) throw VolumeErrors.Exception(VolumeErrors.ImportNotValidated);
        Status = VolumeImportStatus.COMMITTED;
        CommittedAt = now;
        StagedRows = null;
    }

    public void Discard()
    {
        if (Status == VolumeImportStatus.COMMITTED) throw VolumeErrors.Exception(VolumeErrors.ImportAlreadyCommitted);
        if (Status == VolumeImportStatus.DISCARDED) return;
        Status = VolumeImportStatus.DISCARDED;
        StagedRows = null;
    }
}

public sealed class PeriodLockHistory
{
    private PeriodLockHistory() { }

    public PeriodLockHistory(Guid periodId, string action, int lockSeq, Guid? actorId, string? reason, Guid? referenceId)
    {
        PeriodId = periodId;
        Action = action;
        LockSeq = lockSeq;
        ActorId = actorId;
        Reason = reason;
        ReferenceId = referenceId;
        At = DateTimeOffset.UtcNow;
    }

    public long Id { get; private set; }
    public Guid PeriodId { get; private set; }
    public string Action { get; private set; } = "";
    public int LockSeq { get; private set; }
    public Guid? ActorId { get; private set; }
    public string? Reason { get; private set; }
    public Guid? ReferenceId { get; private set; }
    public DateTimeOffset At { get; private set; }
}

public interface IServiceCatalogQuery
{
    Task<string?> GetUomAsync(string serviceCode, CancellationToken ct);
}
