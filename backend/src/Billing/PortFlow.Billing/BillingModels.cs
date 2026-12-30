using System.Net;
using NodaTime;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Events;

namespace PortFlow.Billing;

public static class BillingError
{
    public static readonly ErrorCode NotFound = new("PAY_NOT_FOUND", HttpStatusCode.NotFound, "Không tìm thấy bảng thanh toán");
    public static readonly ErrorCode InvalidInput = new("PAY_INVALID_INPUT", HttpStatusCode.UnprocessableContent, "Dữ liệu bảng thanh toán không hợp lệ");
    public static readonly ErrorCode ContractInactive = new("PAY_CONTRACT_NOT_ACTIVE", HttpStatusCode.UnprocessableContent, "Hợp đồng không hiệu lực trong kỳ");
    public static readonly ErrorCode PriceMissing = new("PAY_PRICE_NOT_FOUND", HttpStatusCode.UnprocessableContent, "Không có bảng giá phù hợp cho dòng dịch vụ");
    public static readonly ErrorCode NegativeTotal = new("PAY_NEGATIVE_TOTAL", HttpStatusCode.UnprocessableContent, "Tổng tiền không được âm");
    public static readonly ErrorCode InvalidState = new("PAY_INVALID_STATE", HttpStatusCode.Conflict, "Trạng thái bảng thanh toán không cho phép thao tác này");
    public static readonly ErrorCode Conflict = new("PAY_VERSION_CONFLICT", HttpStatusCode.Conflict, "Bảng đã thay đổi, vui lòng tải lại");
}

public sealed record CreateLineRequest(string ServiceCode, DateOnly From, DateOnly To, decimal Quantity,
    Guid PriceListId);
public sealed record CreateSheetRequest(Guid ContractId, Guid PeriodId, DateOnly PeriodFrom, DateOnly PeriodTo,
    int VolumeLockSeq, IReadOnlyList<CreateLineRequest> Lines);

public sealed class SheetRow
{
    public Guid Id { get; set; }
    public string Number { get; set; } = "";
    public string Kind { get; set; } = "";
    public string? AdjustmentEffect { get; set; }
    public Guid? AdjustsSheetId { get; set; }
    public Guid ContractId { get; set; }
    public Guid CustomerId { get; set; }
    public Guid PeriodId { get; set; }
    public DateOnly PeriodFrom { get; set; }
    public DateOnly PeriodTo { get; set; }
    public int VolumeLockSeq { get; set; }
    public string Currency { get; set; } = "";
    public string Status { get; set; } = "";
    public decimal Subtotal { get; set; }
    public decimal TaxTotal { get; set; }
    public decimal GrandTotal { get; set; }
    public Guid? WorkflowInstanceId { get; set; }
    public Guid? SigningSessionId { get; set; }
    public Guid? SignedFileId { get; set; }
    public long Version { get; set; }
    public Guid CreatedBy { get; set; }
    public Guid? ReconciledBy { get; set; }
    public bool RequiresESign => true;
}

public sealed class LineRow
{
    public Guid Id { get; set; }
    public Guid SheetId { get; set; }
    public int LineNo { get; set; }
    public string ServiceCode { get; set; } = "";
    public string ServiceNameSnapshot { get; set; } = "";
    public string UomSnapshot { get; set; } = "";
    public DateOnly SegmentFrom { get; set; }
    public DateOnly SegmentTo { get; set; }
    public decimal ActualQuantity { get; set; }
    public decimal BilledQuantity { get; set; }
    public decimal UnitPriceSnapshot { get; set; }
    public Guid? PriceListId { get; set; }
    public int? PriceListVersion { get; set; }
    public decimal AutoAmount { get; set; }
    public decimal ManualDelta { get; set; }
    public string? ManualReason { get; set; }
    public decimal Amount { get; set; }
    public decimal TaxRateSnapshot { get; set; }
    public decimal TaxAmount { get; set; }
    public bool Mandatory { get; set; }
    public Guid? AdjustsLineId { get; set; }
}

public sealed record PendingCorrection(string Reason, string? RequestedBy, Instant RequestedAt);

public sealed record SheetDetail(SheetRow Sheet, IReadOnlyList<LineRow> Lines)
{
    public string? ContractNumber { get; init; }
    public string? CustomerName { get; init; }
    public string? CreatedByName { get; init; }
    public string? ReconciledByName { get; init; }
    public PendingCorrection? PendingCorrection { get; init; }
}
public sealed record EditBillingLine(decimal Delta, string Reason, long ExpectedVersion);
public sealed record BillingVersion(long ExpectedVersion);
public sealed record BillingCorrection(long ExpectedVersion, string Reason);
public sealed record CreateAdjustment(string Effect, string Reason);
public sealed record AddAdjustmentLine(Guid OriginalLineId, decimal Quantity, long ExpectedVersion);
[Externalized("portflow.events::billing.issued")]
public sealed record BillingIssued(EventMetadata Metadata, Guid SheetId, string Number, Guid RecipientId) : IDomainEvent;

public static class BillingMath
{
    public static decimal Round(decimal amount) => decimal.Round(amount, 2, MidpointRounding.AwayFromZero);

    public static (decimal Auto, decimal Amount, decimal Tax) Calculate(decimal quantity, decimal price,
        decimal delta, decimal taxRate)
    {
        if (quantity < 0 || price < 0 || taxRate is < 0 or >= 1 ||
            decimal.Round(quantity, 3) != quantity || decimal.Round(delta, 2) != delta)
            throw new DomainException(BillingError.InvalidInput);
        var auto = Round(quantity * price);
        var amount = auto + delta;
        if (amount < 0) throw new DomainException(BillingError.NegativeTotal);
        return (auto, amount, Round(amount * taxRate));
    }

    public static (decimal Subtotal, decimal Tax, decimal Total) Totals(IEnumerable<LineRow> lines)
    {
        var all = lines.ToList();
        var subtotal = all.Sum(line => line.Amount);
        var tax = all.Sum(line => line.TaxAmount);
        return (subtotal, tax, subtotal + tax);
    }
}
