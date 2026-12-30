using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Idempotency;
using PortFlow.Shared.Security;

namespace PortFlow.Billing;

[ApiController]
[Route("api/v1/payment-sheets")]
public sealed class PaymentSheetsController(BillingService billing, ICurrentUserProvider users, BillingDocumentRenderer renderer, ISigningOtpGuard otpGuard) : ControllerBase
{
    [HttpGet]
    [RequirePermission("PaymentSheet.Read")]
    public Task<PortFlow.Shared.Web.PageResponse<SheetRow>> List([FromQuery] string? status,
        [FromQuery] string? q = null,
        [FromQuery] int page = 0, [FromQuery] int size = 20) =>
        billing.ListAsync(status, page, size, HttpContext.RequestAborted, q);

    [HttpGet("{id:guid}")]
    [RequirePermission("PaymentSheet.Read")]
    public Task<SheetDetail> Detail(Guid id) => billing.DetailAsync(id, HttpContext.RequestAborted);

    [HttpPost]
    [RequirePermission("PaymentSheet.Create")]
    [Idempotent]
    public async Task<ActionResult<SheetDetail>> Create([FromBody] CreateSheetRequest request)
    {
        var created = await billing.CreateAsync(request, users.Current().Id, HttpContext.RequestAborted);
        return CreatedAtAction(nameof(Detail), new { id = created.Sheet.Id }, created);
    }

    [HttpPatch("{id:guid}/lines/{lineId:guid}"), RequirePermission("PaymentSheet.Create")]
    public Task<SheetDetail> Edit(Guid id, Guid lineId, EditBillingLine request) => billing.EditAsync(id, lineId, request, HttpContext.RequestAborted);

    [HttpPost("{id:guid}/request-correction"), RequirePermission("PaymentSheet.Create"), Idempotent]
    public async Task<ActionResult<SheetDetail>> RequestCorrection(Guid id, BillingCorrection request) =>
        Ok(await billing.CorrectAsync(id, request, false, HttpContext.RequestAborted));

    [HttpPost("{id:guid}/recalculate"), RequirePermission("PaymentSheet.Create"), Idempotent]
    public async Task<ActionResult<SheetDetail>> Recalculate(Guid id, BillingCorrection request) =>
        Ok(await billing.CorrectAsync(id, request, true, HttpContext.RequestAborted));

    [HttpPost("{id:guid}/reconcile"), RequirePermission("PaymentSheet.Reconcile"), Idempotent]
    public async Task<ActionResult<SheetDetail>> Reconcile(Guid id, BillingVersion request) => Ok(await billing.ReconcileAsync(id, request, HttpContext.RequestAborted));

    [HttpPost("{id:guid}/submit"), RequirePermission("PaymentSheet.Submit"), Idempotent]
    public async Task<ActionResult<SheetDetail>> Submit(Guid id, BillingVersion request) => Ok(await billing.SubmitAsync(id, request, HttpContext.RequestAborted));

    [HttpPost("{id:guid}/send-esign"), Authorize, Idempotent]
    public async Task<ActionResult<SheetDetail>> SendSigning(Guid id, [FromHeader(Name = ISigningOtpGuard.HeaderName)] string? otpChallenge)
    {
        if (!users.Current().Roles.Contains("DIRECTOR"))
            throw new DomainException(SysErrorCode.SYS_FORBIDDEN, "Chỉ Ban Giám đốc mới có quyền ký điện tử bảng thanh toán.");
        await otpGuard.RequireVerifiedAsync(ISigningOtpGuard.ParseHeader(otpChallenge), "PAYMENT_SHEET", id, HttpContext.RequestAborted);
        return Ok(await billing.SendSigningAsync(id, HttpContext.RequestAborted));
    }

    [HttpPost("{id:guid}/issue"), RequirePermission("PaymentSheet.Publish"), Idempotent]
    public async Task<ActionResult<SheetDetail>> Issue(Guid id, BillingVersion request) => Ok(await billing.IssueAsync(id, request, HttpContext.RequestAborted));

    [HttpPost("{id:guid}/adjustments"), RequirePermission("PaymentSheet.Adjust"), Idempotent]
    public async Task<ActionResult<SheetDetail>> Adjustment(Guid id, CreateAdjustment request) => Ok(await billing.AdjustmentAsync(id, request, HttpContext.RequestAborted));

    [HttpPost("{id:guid}/adjustment-lines"), RequirePermission("PaymentSheet.Adjust"), Idempotent]
    public async Task<ActionResult<SheetDetail>> AdjustmentLine(Guid id, AddAdjustmentLine request) => Ok(await billing.AddAdjustmentLineAsync(id, request, HttpContext.RequestAborted));

    [HttpGet("{id:guid}/pdf"), RequirePermission("PaymentSheet.Read")]
    public async Task<IActionResult> Pdf(Guid id)
    {
        var document = await renderer.RenderAsync(id, HttpContext.RequestAborted);
        return File(document.Content, document.ContentType, document.FileName);
    }
}
