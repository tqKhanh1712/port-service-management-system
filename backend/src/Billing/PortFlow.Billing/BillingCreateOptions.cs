using Dapper;
using Microsoft.AspNetCore.Mvc;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Security;

namespace PortFlow.Billing;

public sealed class BillingContractOption
{
    public Guid Id { get; set; }
    public string Number { get; set; } = "";
    public string Title { get; set; } = "";
    public string CustomerName { get; set; } = "";
    public string EffectiveFrom { get; set; } = "";
    public string EffectiveTo { get; set; } = "";
    public string Currency { get; set; } = "";
}
public sealed class BillingPeriodOption
{
    public Guid Id { get; set; }
    public Guid ContractId { get; set; }
    public string PeriodFrom { get; set; } = "";
    public string PeriodTo { get; set; } = "";
    public int LockSeq { get; set; }
    public string Status { get; set; } = "";
}
public sealed class BillingServiceOption
{
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string Uom { get; set; } = "";
    public bool Mandatory { get; set; }
    public Guid PriceListId { get; set; }
    public string PriceListCode { get; set; } = "";
    public decimal UnitPrice { get; set; }
    public decimal TaxRate { get; set; }
    public string SegmentFrom { get; set; } = "";
    public string SegmentTo { get; set; } = "";
}
public sealed class BillingVolumeOption
{
    public string ServiceCode { get; set; } = "";
    public string SegmentFrom { get; set; } = "";
    public string SegmentTo { get; set; } = "";
    public decimal Quantity { get; set; }
    public decimal BilledQuantity { get; set; }
    public decimal Amount { get; set; }
    public decimal TaxAmount { get; set; }
}
public sealed record BillingCreateOptions(IReadOnlyList<BillingContractOption> Contracts,
    IReadOnlyList<BillingPeriodOption> Periods, IReadOnlyList<BillingServiceOption> Services,
    IReadOnlyList<BillingVolumeOption> Volumes);

[ApiController]
[Route("api/v1/payment-sheets/create-options")]
public sealed class BillingCreateOptionsController(DbSession session, BillingService billing) : ControllerBase
{
    [HttpGet]
    [RequirePermission("PaymentSheet.Create")]
    public async Task<BillingCreateOptions> Get([FromQuery] Guid? contractId,
        [FromQuery] Guid? periodId, CancellationToken ct)
    {
        var connection = await session.OpenAsync(ct);
        var eligiblePeriods = (await connection.QueryAsync<BillingPeriodOption>(new CommandDefinition("""
            SELECT p.id AS "Id", p.contract_id AS "ContractId",
                   p.period_from::text AS "PeriodFrom", p.period_to::text AS "PeriodTo",
                   p.lock_seq AS "LockSeq", p.status AS "Status"
            FROM volume.volume_period p
            WHERE p.status='LOCKED'
              AND EXISTS (SELECT 1 FROM contract.contract_active_period active
                  WHERE active.contract_id=p.contract_id AND active.valid_from<=p.period_to AND active.valid_to>=p.period_from)
              AND NOT EXISTS (SELECT 1 FROM billing.payment_sheet b WHERE b.contract_id=p.contract_id
                  AND b.period_id=p.id AND b.kind='ORIGINAL' AND b.status<>'REJECTED')
            ORDER BY p.period_from DESC
            """, cancellationToken: ct))).AsList();
        var eligibleContractIds = eligiblePeriods.Select(p => p.ContractId).Distinct().ToArray();
        var contracts = (await connection.QueryAsync<BillingContractOption>(new CommandDefinition("""
            SELECT c.id AS "Id", c.number AS "Number", c.title AS "Title",
                   customer.name AS "CustomerName", c.effective_from::text AS "EffectiveFrom",
                   c.effective_to::text AS "EffectiveTo", c.currency AS "Currency"
            FROM contract.contract c JOIN customer.customer customer ON customer.id=c.customer_id
            WHERE c.id=ANY(@eligibleContractIds) OR (c.status='ACTIVE' AND EXISTS (
                SELECT 1 FROM contract.contract_active_period active WHERE active.contract_id=c.id))
            ORDER BY c.number
            """, new { eligibleContractIds }, cancellationToken: ct))).AsList();
        var periods = contractId is { } id ? eligiblePeriods.Where(p => p.ContractId == id).ToArray() : eligiblePeriods.ToArray();
        IReadOnlyList<LineRow> preview = contractId is { } selectedContract && periodId is { } selectedPeriod
            ? await billing.PreviewAsync(selectedContract, selectedPeriod, ct) : [];
        var priceIds = preview.Select(line => line.PriceListId!.Value).Distinct().ToArray();
        var priceCodes = (await connection.QueryAsync<(Guid Id, string Code)>(new CommandDefinition(
            "SELECT id, code FROM pricing.price_list WHERE id=ANY(@priceIds)", new { priceIds }, cancellationToken: ct)))
            .ToDictionary(p => p.Id, p => p.Code);
        var services = preview.Select(line => new BillingServiceOption
        {
            Code = line.ServiceCode, Name = line.ServiceNameSnapshot, Uom = line.UomSnapshot,
            Mandatory = line.Mandatory, PriceListId = line.PriceListId!.Value,
            PriceListCode = priceCodes[line.PriceListId.Value], UnitPrice = line.UnitPriceSnapshot, TaxRate = line.TaxRateSnapshot,
            SegmentFrom = line.SegmentFrom.ToString("yyyy-MM-dd"), SegmentTo = line.SegmentTo.ToString("yyyy-MM-dd")
        }).ToArray();
        var volumes = preview.Select(line => new BillingVolumeOption
        {
            ServiceCode = line.ServiceCode, SegmentFrom = line.SegmentFrom.ToString("yyyy-MM-dd"),
            SegmentTo = line.SegmentTo.ToString("yyyy-MM-dd"), Quantity = line.ActualQuantity, BilledQuantity = line.BilledQuantity,
            Amount = line.Amount, TaxAmount = line.TaxAmount
        }).ToArray();
        return new BillingCreateOptions(contracts, periods, services, volumes);
    }
}
