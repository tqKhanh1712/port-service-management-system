using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using PortFlow.Pricing.Application;

namespace PortFlow.Pricing.Web;

[ApiController]
[Route("api/v1/pricing-notifications")]
[Authorize]
public sealed class PricingNotificationController(PricingNotifications notifications) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct) =>
        Ok(await notifications.ListAsync(ct));

    [HttpPut("{id:guid}/read")]
    public async Task<IActionResult> Read(Guid id, CancellationToken ct) =>
        await notifications.MarkReadAsync(id, ct) == 0 ? NotFound() : NoContent();
}
