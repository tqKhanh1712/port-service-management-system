using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using NodaTime.Text;
using PortFlow.Contract.Api;
using PortFlow.Contract.Application;
using PortFlow.Contract.Domain;
using PortFlow.Contract.Infrastructure;
using PortFlow.ESign.Api;
using PortFlow.Identity.Api;
using PortFlow.Shared.Attachment;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Idempotency;
using PortFlow.Shared.Security;
using PortFlow.Shared.Web;
using PortFlow.Workflow.Api;

namespace PortFlow.Contract.Web;
[ApiController]
[Route("api/v1/contracts")]
public sealed class ContractController(ContractCommandService commands, ContractViewService views, IUserDirectory users, ICurrentUserProvider current, IServiceProvider services, ISigningOtpGuard otpGuard) : ControllerBase
{
    private CancellationToken Ct => HttpContext.RequestAborted;

    [HttpGet, RequirePermission(Permission.CONTRACT_READ)]
    public async Task<PageResponse<ContractListItem>> List([FromQuery] Guid? customerId, [FromQuery] string? status, [FromQuery] string? q, [FromQuery] int? expiringWithinDays, [FromQuery] int page = 0, [FromQuery] int size = 20)
    {
        page = Math.Max(0, page);
        size = Math.Clamp(size, 1, 100);
        var result = await views.ListAsync(current.Current(), new(customerId, status, q, expiringWithinDays), page, size, Ct);
        return new(result.Items, result.Total, page, size);
    }

    [HttpPost, Idempotent, RequirePermission(Permission.CONTRACT_CREATE)]
    public async Task<ActionResult<ContractResponse>> Create(ContractRequest request)
    {
        var c = await commands.CreateAsync(current.Current(), request.ToDraft(), Ct);
        Response.Headers.ETag = Etag(c.Version);
        return StatusCode(201, await Detail(c.Id));
    }

    [HttpGet("{id:guid}"), RequirePermission(Permission.CONTRACT_READ)]
    public async Task<ActionResult<ContractResponse>> Get(Guid id)
    {
        var d = await Detail(id);
        Response.Headers.ETag = Etag(d.Version);
        return Ok(d);
    }

    [HttpPut("{id:guid}"), RequirePermission(Permission.CONTRACT_UPDATE)]
    public async Task<ActionResult<ContractResponse>> Update(Guid id, ContractRequest request, [FromHeader(Name = "If-Match")] string? ifMatch)
    {
        var c = await commands.UpdateAsync(current.Current(), id, ParseVersion(ifMatch), request.ToDraft(), Ct);
        Response.Headers.ETag = Etag(c.Version);
        return Ok(await Detail(id));
    }

    [HttpDelete("{id:guid}"), RequirePermission(Permission.CONTRACT_CREATE)]
    public async Task<IActionResult> Delete(Guid id)
    {
        await commands.DeleteAsync(current.Current(), id, Ct);
        return NoContent();
    }

    [HttpPost("{id:guid}/submit"), Idempotent, RequirePermission(Permission.CONTRACT_SUBMIT)]
    public async Task<ActionResult<SubmitResponse>> Submit(Guid id)
    {
        var s = await commands.SubmitAsync(current.Current(), id, Ct);
        return StatusCode(202, await SubmitResponse.OfAsync(s.Contract.Id, s.Contract.Status.ToString(), s.Contract.Revision, s.Workflow, users, Ct));
    }

    [HttpPost("{id:guid}/send-esign"), Idempotent, Authorize]
    public async Task<ActionResult<ContractResponse>> SendESign(Guid id, [FromHeader(Name = ISigningOtpGuard.HeaderName)] string? otpChallenge)
    {
        var actor = current.Current();
        if (!actor.Roles.Contains("DIRECTOR"))
            throw new DomainException(SysErrorCode.SYS_FORBIDDEN, "Chỉ Ban Giám đốc mới có quyền ký điện tử hợp đồng.");
        await otpGuard.RequireVerifiedAsync(ISigningOtpGuard.ParseHeader(otpChallenge), "CONTRACT", id, Ct);
        var signing = services.GetRequiredService<ISigningService>();
        await signing.RequestAsync("CONTRACT", id, actor, Ct);
        return Ok(await Detail(id));
    }

    [HttpPost("{id:guid}/cancel"), Idempotent, RequirePermission(Permission.CONTRACT_CANCEL)]
    public async Task<ActionResult<ContractResponse>> Cancel(Guid id, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ReasonRequest? request)
    {
        await commands.CancelAsync(current.Current(), id, request?.Reason, Ct);
        return Ok(await Detail(id));
    }

    [HttpPost("{id:guid}/clone"), Idempotent, RequirePermission(Permission.CONTRACT_CLONE)]
    public async Task<ActionResult<ContractResponse>> Clone(Guid id)
    {
        var c = await commands.CloneAsNewDraftAsync(current.Current(), id, Ct);
        return StatusCode(201, await Detail(c.Id));
    }

    [HttpPatch("{id:guid}/metadata"), RequirePermission(Permission.CONTRACT_UPDATE)]
    public async Task<ContractResponse> Patch(Guid id, Dictionary<string, JsonElement> patch)
    {
        var others = patch.Keys.Where(k => k != "title").ToHashSet();
        var title = patch.TryGetValue("title", out var v) && v.ValueKind != JsonValueKind.Null ? v.ToString() : null;
        if (title is null && others.Count == 0)
            throw new DomainException(SysErrorCode.SYS_VALIDATION, "No fields to update");
        await commands.PatchMetadataAsync(current.Current(), id, title, others, Ct);
        return await Detail(id);
    }

    [HttpGet("{id:guid}/history"), RequirePermission(Permission.CONTRACT_READ)]
    public Task<IReadOnlyList<HistoryItem>> History(Guid id) => views.HistoryAsync(current.Current(), id, Ct);
    [HttpGet("{id:guid}/versions"), RequirePermission(Permission.CONTRACT_READ)]
    public Task<IReadOnlyList<VersionItem>> Versions(Guid id) => views.VersionsAsync(current.Current(), id, Ct);
    [HttpGet("{id:guid}/versions/diff"), RequirePermission(Permission.CONTRACT_READ)]
    public Task<ContractVersionDiffDto> Diff(Guid id, [FromQuery, BindRequired] int from, [FromQuery, BindRequired] int to) => views.DiffAsync(current.Current(), id, from, to, Ct);
    [HttpGet("{id:guid}/terms"), RequirePermission(Permission.CONTRACT_READ)]
    public async Task<ContractTermsDto> Terms(Guid id, [FromQuery] string? at) => await views.TermsAtAsync(current.Current(), id, ParseDate(at), Ct) ?? throw new DomainException(ContractErrorCode.CTR_NOT_FOUND, "Contract has no terms effective on this date (not yet approved or before the effective date)");
    private async Task<ContractResponse> Detail(Guid id) => ContractResponse.Of(await views.DetailAsync(current.Current(), id, Ct));
    public static string Etag(long? version) => "\"" + version + "\"";
    public static long? ParseVersion(string? s)
    {
        if (s is null)
            return null;
        var tag = s.Trim();
        if (tag.Length >= 3 && tag[0] == '"' && tag[^1] == '"' &&
            long.TryParse(tag.AsSpan(1, tag.Length - 2), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var version))
            return version;
        throw new DomainException(SysErrorCode.SYS_BAD_REQUEST, "If-Match must contain a single quoted non-negative version, e.g. \"0\"");
    }

    private static LocalDate? ParseDate(string? s)
    {
        if (s is null)
            return null;
        var p = LocalDatePattern.Iso.Parse(s);
        if (!p.Success)
            throw new DomainException(SysErrorCode.SYS_VALIDATION, "Invalid date");
        return p.Value;
    }

    public sealed record MoneyDto(decimal? Amount, string? Currency);
    public sealed record PaymentTermsDto(int? PaymentDays, string? Method, string? Note);
    public sealed record ServiceDto(string ServiceCode, bool? Mandatory);
    public sealed record ContractRequest(Guid? CustomerId, string? Title, LocalDate? EffectiveFrom, LocalDate? EffectiveTo, MoneyDto? Value, PaymentTermsDto? PaymentTerms, string? ServiceTerms, IReadOnlyList<ServiceDto>? Services)
    {
        public ContractDraft ToDraft()
        {
            if (Value?.Amount is null || PaymentTerms?.PaymentDays is null)
                throw new DomainException(SysErrorCode.SYS_VALIDATION, "Missing value or payment terms");
            if (CustomerId is null || EffectiveFrom is null || EffectiveTo is null)
                throw new DomainException(SysErrorCode.SYS_VALIDATION, "Missing customer, title (1..255), term, value or payment terms");
            return new(CustomerId.Value, Title!, EffectiveFrom.Value, EffectiveTo.Value, Value.Amount.Value, (Value.Currency ?? "VND").Trim().ToUpperInvariant(), new(PaymentTerms.PaymentDays.Value, PaymentTerms.Method!, PaymentTerms.Note), ServiceTerms, Services?.Select(s => new ServiceRequest(s.ServiceCode, s.Mandatory)).ToList() ?? []);
        }
    }

    public sealed record ReasonRequest(string? Reason);
    public sealed record ServiceLine(string ServiceCode, bool Mandatory, LocalDate? ValidFrom, Guid? SourceAddendumId);
    public sealed record ContractResponse(Guid Id, string Number, Guid CustomerId, string? CustomerName, string? CustomerStatus, string Title, LocalDate EffectiveFrom, LocalDate EffectiveTo, MoneyDto Value, PaymentTerms PaymentTerms, string? ServiceTerms, IReadOnlyList<ServiceLine> Services, string Status, int Revision, bool RequiresESign, string SigningState, Guid? SupersedesContractId, Guid OwnerDepartmentId, Guid? SubmitterId, Instant? ApprovedAt, Instant? ActivatedAt, string? CancelReason, long? Version, Instant CreatedAt, Instant UpdatedAt, IReadOnlyList<string> AllowedActions, CurrentStep? Workflow, ContractTermsDto? CurrentTerms, IReadOnlyList<AttachmentRef> Attachments)
    {
        public static ContractResponse Of(ContractDetail d)
        {
            var c = d.Contract;
            return new(c.Id, c.Number, c.CustomerId, d.CustomerName, d.CustomerStatus, c.Title, c.EffectiveFrom, c.EffectiveTo, new(c.Value, c.Currency), c.PaymentTerms, c.ServiceTerms, c.Services.Select(s => new ServiceLine(s.ServiceCode, s.Mandatory, s.ValidFrom, s.SourceAddendumId)).ToList(), c.Status.ToString(), c.Revision, c.RequiresESign, c.SigningState.ToString(), c.SupersedesContractId, c.OwnerDepartmentId, c.SubmitterId, c.ApprovedAt, c.ActivatedAt, c.CancelReason, c.Version, c.CreatedAt, c.UpdatedAt, d.AllowedActions, d.Workflow, d.CurrentTerms, d.Attachments);
        }
    }

    public sealed record Assignee(Guid Id, string? FullName);
    public sealed record WorkflowStep(int? Order, string? Name, IReadOnlyList<Assignee> Assignees, Instant? DueAt);
    public sealed record WorkflowInfo(Guid InstanceId, string Status, int Round, WorkflowStep? CurrentStep);
    public sealed record SubmitResponse(Guid Id, string Status, int Revision, WorkflowInfo Workflow)
    {
        public static async Task<SubmitResponse> OfAsync(Guid id, string status, int revision, WorkflowStartResult s, IUserDirectory users, CancellationToken ct)
        {
            var names = await users.FullNamesAsync(s.AssigneeIds, ct);
            return new(id, status, revision, new(s.InstanceId, s.Status, s.Round, s.CurrentStepOrder is null ? null : new(s.CurrentStepOrder, s.CurrentStepName, s.AssigneeIds.Select(a => new Assignee(a, names.GetValueOrDefault(a))).ToList(), s.DueAt)));
        }
    }
}
