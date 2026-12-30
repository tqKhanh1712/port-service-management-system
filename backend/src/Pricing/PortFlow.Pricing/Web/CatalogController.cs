using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using PortFlow.Identity.Api;
using PortFlow.Pricing.Application;
using PortFlow.Shared.Idempotency;
using PortFlow.Shared.Security;

namespace PortFlow.Pricing.Web;

[ApiController]
[Route("api/v1")]
[Authorize]
public sealed class CatalogController(CatalogService service) : ControllerBase
{
    [HttpGet("service-groups")]
    public async Task<IActionResult> Groups(CancellationToken ct) => Ok(await service.GroupsAsync(ct));

    [HttpGet("services")]
    public async Task<IActionResult> Services([FromQuery] string? groupCode, [FromQuery] bool? active,
                                              [FromQuery] string? q,
                                              CancellationToken ct) => Ok(await service.ServicesAsync(groupCode, active,
                                                                                                      q, ct));

    [HttpPost("service-groups")]
    [RequirePermission(Permission.SERVICE_CATALOG_MANAGE)]
    [Idempotent]
    public async Task<IActionResult> CreateGroup([FromBody] GroupInput input, CancellationToken ct) =>
        StatusCode(201, await service.CreateGroupAsync(input, ct));

    [HttpPost("services")]
    [RequirePermission(Permission.SERVICE_CATALOG_MANAGE)]
    [Idempotent]
    public async Task<IActionResult> Create([FromBody] ServiceInput input, CancellationToken ct) =>
        StatusCode(201, await service.CreateServiceAsync(input, ct));

    [HttpPut("services/{id:guid}")]
    [RequirePermission(Permission.SERVICE_CATALOG_MANAGE)]
    public async Task<IActionResult> Update(Guid id, [FromBody] ServiceInput input, CancellationToken ct) =>
        Ok(await service.UpdateServiceAsync(id, input, ct));

    [HttpPost("services/{id:guid}/deactivate")]
    [RequirePermission(Permission.SERVICE_CATALOG_MANAGE)]
    [Idempotent]
    public async Task<IActionResult> Deactivate(Guid id, CancellationToken ct) =>
        Ok(await service.DeactivateServiceAsync(id, ct));
}
