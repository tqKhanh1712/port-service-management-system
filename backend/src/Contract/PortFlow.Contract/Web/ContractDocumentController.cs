using Microsoft.AspNetCore.Mvc;
using PortFlow.Contract.Application;
using PortFlow.ESign.Api;
using PortFlow.Identity.Api;
using PortFlow.Shared.Security;

namespace PortFlow.Contract.Web;
[ApiController, Route("api/v1")]
public sealed class ContractDocumentController(ContractDocumentService documents, ICurrentUserProvider users) : ControllerBase
{
    [HttpGet("contracts/{id:guid}/pdf"), RequirePermission(Permission.CONTRACT_READ)]
    public async Task<IActionResult> Contract(Guid id) => Pdf(await documents.PreviewContractAsync(users.Current(), id, HttpContext.RequestAborted));
    [HttpGet("addenda/{id:guid}/pdf"), RequirePermission(Permission.CONTRACT_READ)]
    public async Task<IActionResult> Addendum(Guid id) => Pdf(await documents.PreviewAddendumAsync(users.Current(), id, HttpContext.RequestAborted));
    private IActionResult Pdf(RenderedDocument d)
    {
        var disposition = new System.Net.Http.Headers.ContentDispositionHeaderValue("inline")
        {
            FileNameStar = d.FileName
        };
        Response.Headers.ContentDisposition = disposition.ToString();
        Response.Headers["X-Document-Draft"] = d.Draft ? "true" : "false";
        Response.Headers["X-Document-Sha256"] = d.Sha256;
        Response.Headers.AccessControlExposeHeaders = "Content-Disposition, X-Document-Draft, X-Document-Sha256";
        Response.Headers.CacheControl = "no-store";
        return File(d.Content, d.ContentType);
    }
}
