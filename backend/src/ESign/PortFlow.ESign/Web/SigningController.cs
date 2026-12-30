using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using PortFlow.ESign.Api;
using PortFlow.ESign.Application;
using PortFlow.ESign.Domain;
using PortFlow.ESign.Infrastructure;
using PortFlow.Shared.Idempotency;
using PortFlow.Shared.Security;

namespace PortFlow.ESign.Web;

[ApiController, Route("api/v1/signing-sessions"), Authorize]
public sealed class SigningController(SigningService service, SigningRepository repo, SigningHandlers handlers,
    SigningFileStore files, ICurrentUserProvider users) : ControllerBase
{
    [HttpGet]
    public async Task<object> List([FromQuery] string documentType, [FromQuery] Guid documentId, [FromQuery] int page = 0, [FromQuery] int size = 20)
    {
        ValidatePage(page, size); var ct = HttpContext.RequestAborted;
        await handlers.Get(documentType).CheckReadAsync(documentId, users.Current(), ct);
        var all = await repo.QueryAsync("WHERE document_type=@documentType AND document_id=@documentId ORDER BY created_at DESC,id DESC LIMIT @size OFFSET @offset", new { documentType, documentId, size, offset = page * size }, ct);
        var views = new List<SigningSessionView>(); foreach (var row in all) views.Add(await repo.ViewAsync(row, ct));
        return new { items = views, total = await repo.CountAsync(documentType, documentId, ct), page, size };
    }
    [HttpGet("{id:guid}")]
    public async Task<SigningSessionView> Detail(Guid id) => await repo.ViewAsync(await service.ReadAsync(id, users.Current(), HttpContext.RequestAborted), HttpContext.RequestAborted);
    [HttpPost("{id:guid}/cancel"), RequirePermission("ESign.Cancel"), Idempotent]
    public async Task<IActionResult> Cancel(Guid id, [FromBody] CancelBody body) { await service.CancelAsync(id, body.Reason, users.Current(), HttpContext.RequestAborted); return Ok(new { status = "CANCELLED" }); }
    [HttpPost("{id:guid}/retry"), RequirePermission("ESign.Admin"), Idempotent]
    public async Task<IActionResult> Retry(Guid id) { await service.RetryAsync(id, users.Current(), HttpContext.RequestAborted); return Ok(new { status = "PENDING_SEND" }); }
    [HttpGet("{id:guid}/files/{kind}")]
    public async Task<object> FileUrl(Guid id, string kind)
    {
        var row = await service.ReadAsync(id, users.Current(), HttpContext.RequestAborted);
        var file = kind switch { "original" => row.FileId, "signed" => row.SignedFileId, _ => null };
        if (file is null) throw SigningRules.Error("SIG_FILE_NOT_FOUND", System.Net.HttpStatusCode.NotFound);
        return new { url = await files.UrlAsync(file.Value, HttpContext.RequestAborted), expiresIn = 300 };
    }
    [HttpGet("{id:guid}/files/{kind}/content")]
    public async Task<IActionResult> FileContent(Guid id, string kind)
    {
        var row = await service.ReadAsync(id, users.Current(), HttpContext.RequestAborted);
        var file = kind switch { "original" => row.FileId, "signed" => row.SignedFileId, _ => null };
        var sha = kind switch { "original" => row.FileSha256, "signed" => row.SignedFileSha256, _ => null };
        if (file is null) throw SigningRules.Error("SIG_FILE_NOT_FOUND", System.Net.HttpStatusCode.NotFound);
        var bytes = await files.ReadAsync(file.Value, HttpContext.RequestAborted);
        if (!string.IsNullOrWhiteSpace(sha)) Response.Headers["X-Document-Sha256"] = sha;
        Response.Headers["X-Document-Draft"] = "false";
        Response.Headers["X-Document-Signed"] = kind == "signed" ? "true" : "false";
        return File(bytes, "application/pdf", $"{row.DocumentType.ToLowerInvariant()}-{row.DocumentId:N}-{kind}.pdf");
    }
    internal static void ValidatePage(int page, int size) { if (page < 0 || size is < 1 or > 100 || (long)page * size > int.MaxValue) throw SigningRules.Error("SYS_VALIDATION", System.Net.HttpStatusCode.UnprocessableEntity); }
    public sealed record CancelBody(string? Reason);
}

[ApiController, Route("api/v1/admin/signing-sessions"), RequirePermission("ESign.Admin")]
public sealed class SigningAdminController(SigningRepository repo) : ControllerBase
{
    [HttpGet]
    public async Task<object> List([FromQuery] string status = "PENDING_MANUAL_RETRY", [FromQuery] int page = 0, [FromQuery] int size = 20)
    {
        SigningController.ValidatePage(page, size);
        if (!SigningRules.Active.Concat(SigningRules.Terminal).Contains(status)) throw SigningRules.Error("SYS_VALIDATION", System.Net.HttpStatusCode.UnprocessableEntity);
        var rows = await repo.QueryAsync("WHERE status=@status ORDER BY created_at DESC,id DESC LIMIT @take OFFSET @offset", new { status, take = size + 1, offset = page * size }, HttpContext.RequestAborted);
        return new { items = rows.Take(size).Select(r => new { r.Id, r.DocumentType, r.DocumentId, r.Status, r.Attempt, r.LastError, r.CreatedAt, r.ExpiresAt }), hasMore = rows.Count > size, page, size };
    }
}