using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using PortFlow.Identity.Api;
using PortFlow.Shared.Idempotency;
using PortFlow.Shared.Security;

namespace PortFlow.Volume;

[ApiController, Route("api/v1/volume-periods")]
public sealed class VolumeController(VolumeService service, VolumeExtendedService extended, VolumeImportService imports, IContractQuery contracts, ICurrentUserProvider users, ISigningOtpGuard otpGuard) : ControllerBase
{
    [HttpGet("contracts"), RequirePermission(Permission.VOLUME_READ)]
    public Task<IReadOnlyList<ContractOption>> Contracts() => contracts.ListActiveOptionsAsync(HttpContext.RequestAborted);

    [HttpPost, RequirePermission(Permission.VOLUME_RECORD), Idempotent]
    public async Task<ActionResult<PeriodResponse>> Create(CreatePeriodRequest request) =>
        Ok(await service.CreateAsync(request, users.Current().Id, HttpContext.RequestAborted));
    [HttpGet, RequirePermission(Permission.VOLUME_READ)]
    public Task<IReadOnlyList<PeriodListItem>> List(Guid? contractId, PeriodStatus? status) => service.ListAsync(contractId, status, HttpContext.RequestAborted);
    [HttpGet("{id:guid}"), RequirePermission(Permission.VOLUME_READ)]
    public async Task<ActionResult<PeriodResponse>> Get(Guid id) => (await service.GetAsync(id, HttpContext.RequestAborted)) is { } p ? Ok(p) : NotFound();
    [HttpDelete("{id:guid}"), RequirePermission(Permission.VOLUME_RECORD)]
    public async Task<IActionResult> Delete(Guid id) { await extended.DeletePeriodAsync(id, HttpContext.RequestAborted); return NoContent(); }
    [HttpGet("{id:guid}/records"), RequirePermission(Permission.VOLUME_READ)]
    public Task<RecordPage> Records(Guid id, [FromQuery] RecordListQuery query) => extended.ListRecordsAsync(id, query, HttpContext.RequestAborted);
    [HttpPost("{id:guid}/records:batch"), RequirePermission(Permission.VOLUME_RECORD), Idempotent]
    public async Task<ActionResult<BatchResult>> Records(Guid id, IReadOnlyList<RecordRequest> request) =>
        Ok(await service.AddRecordsAsync(id, request, HttpContext.RequestAborted));
    [HttpPost("{id:guid}/records:confirm"), RequirePermission(Permission.VOLUME_RECORD), Idempotent]
    public async Task<ActionResult<ConfirmRecordsResult>> ConfirmRecords(Guid id, ConfirmRecordsRequest request) =>
        Ok(await extended.ConfirmAsync(id, request, HttpContext.RequestAborted));
    [HttpPut("{id:guid}/records/{recordId:guid}"), RequirePermission(Permission.VOLUME_RECORD), Idempotent]
    public async Task<ActionResult<RecordResponse>> UpdateRecord(Guid id, Guid recordId, UpdateRecordRequest request,
        [FromHeader(Name = "If-Match")] string? ifMatch)
    {
        var rawVersion = ifMatch?.Trim().Trim('"');
        if (!long.TryParse(rawVersion, out var version))
            return StatusCode(StatusCodes.Status428PreconditionRequired, new { errorCode = "VOL_IF_MATCH_REQUIRED", detail = "If-Match record version is required" });
        var result = await extended.UpdateRecordAsync(id, recordId, request with { Version = version }, HttpContext.RequestAborted);
        Response.Headers.ETag = $"\"{result.Version}\"";
        return Ok(result);
    }
    [HttpDelete("{id:guid}/records/{recordId:guid}"), RequirePermission(Permission.VOLUME_RECORD), Idempotent]
    public async Task<IActionResult> DeleteRecord(Guid id, Guid recordId) { await extended.DeleteRecordAsync(id, recordId, HttpContext.RequestAborted); return NoContent(); }
    [HttpPost("{id:guid}/lock"), RequirePermission(Permission.VOLUME_LOCK), Idempotent]
    public async Task<ActionResult<PeriodResponse>> Lock(Guid id, [FromHeader(Name = ISigningOtpGuard.HeaderName)] string? otpChallenge)
    {
        await otpGuard.RequireVerifiedAsync(ISigningOtpGuard.ParseHeader(otpChallenge), "VOLUME_PERIOD", id, HttpContext.RequestAborted);
        return Ok(await service.LockAsync(id, users.Current().Id, HttpContext.RequestAborted));
    }
    [HttpPost("{id:guid}/sign"), RequirePermission(Permission.VOLUME_LOCK), Idempotent]
    public async Task<ActionResult<PeriodResponse>> Sign(Guid id, [FromBody] SignPeriodRequest? request = null, [FromHeader(Name = ISigningOtpGuard.HeaderName)] string? otpChallenge = null)
    {
        await otpGuard.RequireVerifiedAsync(ISigningOtpGuard.ParseHeader(otpChallenge), "VOLUME_PERIOD", id, HttpContext.RequestAborted);
        return Ok(await service.SignAsync(id, request?.Note, HttpContext.RequestAborted));
    }
    [HttpGet("{id:guid}/pdf"), RequirePermission(Permission.VOLUME_READ)]
    public async Task<IActionResult> Pdf(Guid id)
    {
        var (content, fileName) = await service.RenderPdfAsync(id, HttpContext.RequestAborted);
        return File(content, "application/pdf", fileName);
    }
    [HttpPost("{id:guid}/reopen"), RequirePermission(Permission.VOLUME_REOPEN_PERIOD), Idempotent]
    public async Task<ActionResult<PeriodResponse>> Reopen(Guid id, [FromBody] ReopenRequest request) =>
        Ok(await service.ReopenAsync(id, users.Current().Id, request.Reason, HttpContext.RequestAborted));
    [HttpGet("{id:guid}/summary"), RequirePermission(Permission.VOLUME_READ)]
    public Task<VolumeSummary> Summary(Guid id, [FromQuery] string granularity = "PERIOD") =>
        extended.SummaryAsync(id, string.Equals(granularity, "DAY", StringComparison.OrdinalIgnoreCase), HttpContext.RequestAborted);
    [HttpGet("{id:guid}/lock-history"), RequirePermission(Permission.VOLUME_READ)]
    public Task<IReadOnlyList<LockHistoryItem>> LockHistory(Guid id) => extended.LockHistoryAsync(id, HttpContext.RequestAborted);
    [HttpPost("{id:guid}/imports"), RequirePermission(Permission.VOLUME_IMPORT), RequestSizeLimit(10 * 1024 * 1024), Idempotent]
    public async Task<ActionResult<VolumeImportResponse>> Import(Guid id, [FromForm] IFormFile file) =>
        Ok(await imports.ValidateAsync(id, file, users.Current().Id, HttpContext.RequestAborted));
    [HttpPost("{id:guid}/holds"), RequirePermission(Permission.PAYMENT_SHEET_SUBMIT), Idempotent]
    public async Task<IActionResult> Hold(Guid id, HoldRequest request) { await service.AcquireHoldAsync(id, request.SheetId, request.ExpectedLockSeq, HttpContext.RequestAborted); return Ok(); }
    [HttpDelete("{id:guid}/holds/{sheetId:guid}"), RequirePermission(Permission.PAYMENT_SHEET_SUBMIT), Idempotent]
    public async Task<IActionResult> ReleaseHold(Guid id, Guid sheetId) { await service.ReleaseHoldAsync(id, sheetId, HttpContext.RequestAborted); return NoContent(); }
    public sealed record ReopenRequest(string Reason);
    public sealed record SignPeriodRequest(string? Note = null);
    public sealed record HoldRequest(Guid SheetId, int ExpectedLockSeq);
}

[ApiController, Route("api/v1/volume-imports"), RequirePermission(Permission.VOLUME_IMPORT)]
public sealed class VolumeImportController(VolumeImportService imports, ICurrentUserProvider users) : ControllerBase
{
    [HttpGet("{batchId:guid}")]
    public Task<VolumeImportResponse> Get(Guid batchId) => imports.GetAsync(batchId, HttpContext.RequestAborted);

    [HttpPost("{batchId:guid}/commit"), Idempotent]
    public async Task<ActionResult<BatchResult>> Commit(Guid batchId) =>
        Ok(await imports.CommitAsync(batchId, users.Current().Id, HttpContext.RequestAborted));

    [HttpPost("{batchId:guid}/discard"), Idempotent]
    public Task<IActionResult> Discard(Guid batchId) => DiscardAsync(batchId);

    private async Task<IActionResult> DiscardAsync(Guid batchId)
    {
        await imports.DiscardAsync(batchId, users.Current().Id, HttpContext.RequestAborted);
        return NoContent();
    }
}
