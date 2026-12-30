using NodaTime;
using PortFlow.Contract.Api;
using PortFlow.Pricing.Api;
using PortFlow.Pricing.Domain;
using PortFlow.Pricing.Infrastructure;
using PortFlow.Shared.Domain;

namespace PortFlow.Pricing.Application;

/// <summary>Read-only preflight. The consumer repeats chain checks under transaction locks.</summary>
public sealed class ContractPriceChangeGuard(PricingStore db, IServiceCatalogQuery catalog) : IContractPriceChangeGuard
{
    private sealed record Chain(string Currency, string Status, LocalDate ValidFrom, LocalDate? ValidTo, LocalDate? BilledThrough);

    public async Task ValidateAsync(ContractPriceChangeRequest request, CancellationToken ct = default)
    {
        if (request.Lines.Count == 0 || request.Lines.Select(l => l.ServiceCode).Distinct(StringComparer.Ordinal).Count() != request.Lines.Count)
            throw new DomainException(PricingErrorCode.DuplicateLine);
        var services = await catalog.ByCodesAsync(request.Lines.Select(l => l.ServiceCode).ToArray(), ct);
        foreach (var line in request.Lines)
        {
            if (!services.TryGetValue(line.ServiceCode, out var service) || !service.Active)
                throw new DomainException(PricingErrorCode.ServiceInactive);
            if (line.Currency != request.Currency || line.Currency is not ("VND" or "USD"))
                throw new DomainException(PricingErrorCode.ScopeInvalid);
            if (line.UnitPrice < 0 || decimal.Round(line.UnitPrice, 2) != line.UnitPrice || line.UnitPrice > 9999999999999999.99m)
                throw new DomainException(SysErrorCode.SYS_VALIDATION, "Invalid addendum unit price");
        }
        foreach (var group in request.Lines.GroupBy(l => services[l.ServiceCode].GroupCode))
        {
            var chain = await db.QueryAsync<Chain>("""
                SELECT currency, status, valid_from AS ValidFrom, valid_to AS ValidTo, billed_through AS BilledThrough
                FROM pricing.price_list WHERE scope='CONTRACT' AND scope_id=@id AND service_type=@type
                ORDER BY list_version DESC
                """, new { id = request.ContractId, type = group.Key }, ct);
            if (chain.Any(p => p.Status is "DRAFT" or "SUBMITTED"))
                throw new DomainException(PricingErrorCode.VersionConflict);
            var previous = chain.FirstOrDefault(p => p.Status is "APPROVED" or "EFFECTIVE" or "EXPIRED");
            if (previous is not null)
            {
                if (previous.Currency != request.Currency) throw new DomainException(PricingErrorCode.ScopeInvalid);
                PricingApproval.ValidateNewVersionDates(previous.ValidFrom, previous.ValidTo, previous.BilledThrough, request.EffectiveFrom);
            }
        }
    }
}
