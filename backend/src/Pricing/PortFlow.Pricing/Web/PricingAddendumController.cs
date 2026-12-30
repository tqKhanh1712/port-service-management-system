using Microsoft.AspNetCore.Mvc;

using PortFlow.Contract.Api;
using PortFlow.Identity.Api;
using PortFlow.Pricing.Application;
using PortFlow.Pricing.Infrastructure;
using PortFlow.Shared.Idempotency;
using PortFlow.Shared.Security;

namespace PortFlow.Pricing.Web;

[ApiController]
[Route("api/v1/price-lists/addenda")]
[RequirePermission(Permission.PRICE_LIST_READ)]
public sealed class PricingAddendumController(
    IPriceAddendumQuery addenda,
    PriceListService pricing,
    PricingStore db) : ControllerBase
{
    public sealed class ApplicationRow
    {
        public Guid AddendumId { get; set; }
        public string Status { get; set; } = "";
        public string? ErrorCode { get; set; }
        public string? Detail { get; set; }
        public Guid[] PriceListIds { get; set; } = [];
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] Guid contractId, CancellationToken ct)
    {
        await pricing.CheckContractAccessAsync(contractId, ct);
        var sources = await addenda.ForContractAsync(contractId, ct);
        var results = await db.QueryAsync<ApplicationRow>(@"
            SELECT addendum_id AS AddendumId,
                   status,
                   error_code AS ErrorCode,
                   detail,
                   price_list_ids AS PriceListIds
            FROM pricing.addendum_application
            WHERE contract_id = @contractId",
            new { contractId },
            ct);

        return Ok(sources.Select(a => new
        {
            a.Id,
            a.Number,
            a.ContractId,
            a.EffectiveFrom,
            a.Status,
            a.Lines,
            pricing = results.SingleOrDefault(r => r.AddendumId == a.Id),
        }));
    }

    [HttpPost("{id:guid}/apply")]
    [RequirePermission(Permission.PRICE_LIST_CREATE)]
    [Idempotent]
    public async Task<IActionResult> Apply(Guid id, CancellationToken ct)
    {
        var source = await addenda.FindAsync(id, ct);
        if (source is null)
            return NotFound();

        await pricing.CheckContractAccessAsync(source.ContractId, ct);
        await addenda.ApplyAsync(id, ct);
        return Accepted(new { id, status = "EVENT_PUBLISHED" });
    }
}
