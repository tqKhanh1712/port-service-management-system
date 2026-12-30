using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using NodaTime;

using PortFlow.Identity.Api;
using PortFlow.Pricing.Api;
using PortFlow.Pricing.Application;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Idempotency;
using PortFlow.Shared.Security;

namespace PortFlow.Pricing.Web;

[ApiController]
[Route("api/v1/price-lists")]
[Authorize]
public sealed class PriceListController(
    PriceListService service,
    IPricingResolver resolver,
    PricingOptions options) : ControllerBase
{
    [HttpGet]
    [RequirePermission(Permission.PRICE_LIST_READ)]
    public async Task<IActionResult> List(
        [FromQuery] string? scope,
        [FromQuery] Guid? scopeId,
        [FromQuery] string? serviceType,
        [FromQuery] string? status,
        [FromQuery] LocalDate? validAt,
        [FromQuery] bool latestOnly = false,
        [FromQuery] int page = 0,
        [FromQuery] int size = 20,
        CancellationToken ct = default) =>
        Ok(await service.ListAsync(scope, scopeId, serviceType, status, validAt, latestOnly, page, size, ct));

    [HttpGet("{id:guid}")]
    [RequirePermission(Permission.PRICE_LIST_READ)]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct) =>
        Ok(await service.GetAsync(id, ct));

    [HttpPost]
    [RequirePermission(Permission.PRICE_LIST_CREATE)]
    [Idempotent]
    public async Task<IActionResult> Create([FromBody] CreatePriceListInput input, CancellationToken ct) =>
        StatusCode(201, await service.CreateAsync(input, ct));

    [HttpPut("{id:guid}")]
    [RequirePermission(Permission.PRICE_LIST_CREATE)]
    public async Task<IActionResult> UpdateHeader(
        Guid id,
        [FromBody] UpdatePriceListHeaderInput input,
        CancellationToken ct) =>
        Ok(await service.UpdateHeaderAsync(id, ParseIfMatchVersion(), input, ct));

    [HttpPut("{id:guid}/lines")]
    [RequirePermission(Permission.PRICE_LIST_CREATE)]
    public async Task<IActionResult> ReplaceLines(
        Guid id,
        [FromBody] IReadOnlyList<LineInput> lines,
        CancellationToken ct) =>
        Ok(await service.ReplaceLinesAsync(id, ParseIfMatchVersion(), lines, ct));

    [HttpPost("{id:guid}/submit")]
    [RequirePermission(Permission.PRICE_LIST_SUBMIT)]
    [Idempotent]
    public async Task<IActionResult> Submit(Guid id, CancellationToken ct) =>
        Ok(await service.SubmitAsync(id, ct));

    [HttpPost("{id:guid}/revise")]
    [RequirePermission(Permission.PRICE_LIST_CREATE)]
    [Idempotent]
    public async Task<IActionResult> Revise(Guid id, CancellationToken ct) =>
        Ok(await service.ReviseAsync(id, ct));

    [HttpPost("{id:guid}/cancel")]
    [RequirePermission(Permission.PRICE_LIST_CREATE)]
    [Idempotent]
    public async Task<IActionResult> Cancel(
        Guid id,
        [FromBody] CancelPriceListInput? input = null,
        CancellationToken ct = default) =>
        Ok(await service.CancelAsync(id, input?.Reason, ct));

    [HttpPost("{id:guid}/new-version")]
    [RequirePermission(Permission.PRICE_LIST_CREATE)]
    [Idempotent]
    public async Task<IActionResult> NewVersion(
        Guid id,
        [FromBody] NewVersionInput input,
        CancellationToken ct) =>
        StatusCode(201, await service.NewVersionAsync(id, input, ct));

    [HttpGet("{id:guid}/versions")]
    [RequirePermission(Permission.PRICE_LIST_READ)]
    public async Task<IActionResult> Versions(Guid id, CancellationToken ct) =>
        Ok(await service.VersionsAsync(id, ct));

    [HttpGet("{id:guid}/compare")]
    [RequirePermission(Permission.PRICE_LIST_READ)]
    public async Task<IActionResult> Compare(
        Guid id,
        [FromQuery(Name = "with")] Guid otherId,
        CancellationToken ct) =>
        Ok(await service.CompareAsync(id, otherId, ct));

    [HttpGet("{id:guid}/history")]
    [RequirePermission(Permission.PRICE_LIST_READ)]
    public async Task<IActionResult> History(Guid id, CancellationToken ct) =>
        Ok(await service.HistoryAsync(id, ct));

    [HttpGet("overlap-check")]
    [RequirePermission(Permission.PRICE_LIST_READ)]
    public async Task<IActionResult> OverlapCheck(
        [FromQuery] string scope,
        [FromQuery] Guid? scopeId,
        [FromQuery] string serviceType,
        [FromQuery] LocalDate validFrom,
        [FromQuery] LocalDate? validTo,
        [FromQuery] Guid? excludeId,
        CancellationToken ct) =>
        Ok(await service.OverlapCheckAsync(scope, scopeId, serviceType, validFrom, validTo, excludeId, ct));

    [HttpGet("resolve")]
    [RequirePermission(Permission.PRICE_LIST_READ)]
    public async Task<IActionResult> Resolve(
        [FromQuery] Guid contractId,
        [FromQuery] string[] serviceCode,
        [FromQuery] LocalDate from,
        [FromQuery] LocalDate to,
        CancellationToken ct)
    {
        await service.CheckContractAccessAsync(contractId, ct);
        return Ok(await resolver.ResolveAsync(contractId, serviceCode, from, to, ct));
    }

    [HttpGet("resolver-priority")]
    [RequirePermission(Permission.PRICE_LIST_READ)]
    public IActionResult ResolverPriority() => Ok(options.Priority);

    private long ParseIfMatchVersion()
    {
        var raw = Request.Headers.IfMatch.FirstOrDefault()?.Trim().Trim('"');
        if (string.IsNullOrEmpty(raw) || !long.TryParse(raw, out var version) || version < 0)
            throw new DomainException(SysErrorCode.SYS_VALIDATION, "Header If-Match (số version) là bắt buộc và phải hợp lệ.");
        return version;
    }
}
