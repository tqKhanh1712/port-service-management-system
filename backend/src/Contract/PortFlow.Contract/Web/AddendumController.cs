using System.Text.Json;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

using Microsoft.Extensions.DependencyInjection;

using NodaTime;

using PortFlow.Contract.Application;
using PortFlow.Contract.Domain;
using PortFlow.ESign.Api;
using PortFlow.Identity.Api;
using PortFlow.Shared.Idempotency;
using PortFlow.Shared.Attachment;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Security;

namespace PortFlow.Contract.Web;

[ApiController, Route("api/v1")]
public sealed class AddendumController(AddendumCommandService addenda, IUserDirectory users, ICurrentUserProvider current, IAttachmentService attachments, IServiceProvider services, ISigningOtpGuard otpGuard) : ControllerBase
{
    private CancellationToken Ct => HttpContext.RequestAborted;

    [HttpGet("addenda"), RequirePermission(Permission.CONTRACT_READ)]
    public async Task<ActionResult<object>> ListAll([FromQuery] string? q = null, [FromQuery] int size = 100)
    {
        var items = (await addenda.ListAccessibleAsync(current.Current(), q, size, Ct))
            .Select(a => new
            {
                a.Id,
                a.ContractId,
                a.Number,
                Type = a.Type.ToString(),
                Status = a.Status.ToString(),
                RequiresESign = AddendumResponse.EffectiveRequiresESign(a),
                SigningState = a.SigningState.ToString(),
            })
            .ToArray();
        return Ok(new { items, total = items.Length });
    }

    [HttpGet("contracts/{contractId:guid}/addenda"), RequirePermission(Permission.CONTRACT_READ)]
    public async Task<IReadOnlyList<AddendumResponse>> List(Guid contractId)
    {
        var responses = new List<AddendumResponse>();
        foreach (var a in await addenda.ListForContractAsync(current.Current(), contractId, Ct)) responses.Add(await ResponseAsync(a));
        return responses;
    }
    [HttpPost("contracts/{contractId:guid}/addenda"), Idempotent, RequirePermission(Permission.ADDENDUM_CREATE)]
    public async Task<ActionResult<AddendumResponse>> Create(Guid contractId, AddendumRequest request)
    {
        var a = await addenda.CreateAsync(current.Current(), contractId, request.Type, request.EffectiveFrom, request.Changes, Ct);
        Response.Headers.ETag = ContractController.Etag(a.Version);
        return StatusCode(201, await ResponseAsync(a));
    }

    [HttpGet("addenda/{id:guid}"), RequirePermission(Permission.CONTRACT_READ)]
    public async Task<ActionResult<AddendumResponse>> Get(Guid id)
    {
        var a = await addenda.GetAsync(current.Current(), id, Ct);
        Response.Headers.ETag = ContractController.Etag(a.Version);
        return Ok(await ResponseAsync(a));
    }

    [HttpPut("addenda/{id:guid}"), RequirePermission(Permission.ADDENDUM_CREATE)]
    public async Task<AddendumResponse> Update(Guid id, AddendumRequest request, [FromHeader(Name = "If-Match")] string? ifMatch) => await ResponseAsync(await addenda.UpdateAsync(current.Current(), id, ContractController.ParseVersion(ifMatch), request.EffectiveFrom, request.Changes, Ct));
    [HttpPost("addenda/{id:guid}/submit"), Idempotent, RequirePermission(Permission.ADDENDUM_SUBMIT)]
    public async Task<ActionResult<ContractController.SubmitResponse>> Submit(Guid id)
    {
        var s = await addenda.SubmitAsync(current.Current(), id, Ct);
        return StatusCode(202, await ContractController.SubmitResponse.OfAsync(s.Addendum.Id, s.Addendum.Status.ToString(), s.Addendum.Revision, s.Workflow, users, Ct));
    }

    [HttpPost("addenda/{id:guid}/cancel"), Idempotent, RequirePermission(Permission.ADDENDUM_CREATE)]
    public async Task<ActionResult<AddendumResponse>> Cancel(Guid id, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ContractController.ReasonRequest? request) => Ok(await ResponseAsync(await addenda.CancelAsync(current.Current(), id, request?.Reason, Ct)));

    [HttpPost("addenda/{id:guid}/send-esign"), Idempotent, Authorize]
    public async Task<ActionResult<AddendumResponse>> SendESign(Guid id, [FromHeader(Name = ISigningOtpGuard.HeaderName)] string? otpChallenge)
    {
        var actor = current.Current();
        if (!actor.Roles.Contains("DIRECTOR"))
            throw new DomainException(SysErrorCode.SYS_FORBIDDEN, "Chỉ Ban Giám đốc mới có quyền ký điện tử phụ lục hợp đồng.");
        await otpGuard.RequireVerifiedAsync(ISigningOtpGuard.ParseHeader(otpChallenge), "ADDENDUM", id, Ct);
        var signing = services.GetRequiredService<ISigningService>();
        await signing.RequestAsync("ADDENDUM", id, actor, Ct);
        return Ok(await ResponseAsync(await addenda.GetAsync(actor, id, Ct)));
    }
    private async Task<AddendumResponse> ResponseAsync(Addendum a)
    {
        var user = current.Current();
        var files = await attachments.ListAsync("ADDENDUM", a.Id, Ct);
        var (actions, submitBlock) = await addenda.ActionsAsync(a, user, files.Count, Ct);
        return AddendumResponse.Of(a, user, actions, files) with { SubmitBlock = submitBlock };
    }
    public sealed record AddendumRequest(AddendumType? Type, LocalDate? EffectiveFrom, Dictionary<string, JsonElement>? Changes);
    public sealed record AddendumResponse(Guid Id, Guid ContractId, string Number, AddendumType Type, LocalDate EffectiveFrom, AddendumChanges Changes, string Status, int Revision, Guid? SubmitterId, Instant? AppliedAt, string? CancelReason, long? Version, Instant CreatedAt, Instant UpdatedAt, IReadOnlyList<string> AllowedActions, IReadOnlyList<AttachmentRef> Attachments)
    {
        public bool RequiresESign { get; init; }
        public string SigningState { get; init; } = "NOT_REQUIRED";
        public AddendumSubmitBlock? SubmitBlock { get; init; }

        public static bool EffectiveRequiresESign(Addendum a)
        {
            if (a.Status is AddendumStatus.SUBMITTED or AddendumStatus.UNDER_REVIEW && !string.IsNullOrWhiteSpace(a.SubmitConfigSnapshot))
                return ContractSubmissionPolicy.Read(a.SubmitConfigSnapshot).RequiresESign;
            return a.RequiresESign;
        }

        public static AddendumResponse Of(Addendum a, ICurrentUser user, IReadOnlyList<string>? actions = null, IReadOnlyList<AttachmentRef>? files = null) =>
            new(a.Id, a.ContractId, a.Number, a.Type, a.EffectiveFrom, a.Changes, a.Status.ToString(), a.Revision, a.SubmitterId, a.AppliedAt, a.CancelReason, a.Version, a.CreatedAt, a.UpdatedAt, actions ?? AddendumCommandService.AllowedActions(a, user), files ?? [])
            {
                RequiresESign = EffectiveRequiresESign(a),
                SigningState = a.SigningState.ToString(),
            };
    }
}