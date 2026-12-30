using NodaTime;
using Microsoft.Extensions.DependencyInjection;
using PortFlow.Contract.Api;
using PortFlow.Contract.Infrastructure;
using PortFlow.Shared.Domain;

using PortFlow.Contract.Domain;
namespace PortFlow.Contract.Application;

// Internal domain adapter for the public Contract.Api guard. Tests may replace this seam.
internal interface IPriceChangePreflight
{
    Task ValidateAsync(Guid contractId, Guid? addendumId, PriceChange changes, LocalDate effectiveFrom, CancellationToken ct);
}
internal sealed class PricingPreflightAdapter(IServiceProvider services,
    ContractDbContext db) : IPriceChangePreflight
{
    public async Task ValidateAsync(Guid contractId, Guid? addendumId, PriceChange changes, LocalDate effectiveFrom, CancellationToken ct)
    {
        var guard = services.GetService<IContractPriceChangeGuard>()
            ?? throw new DomainException(AddendumErrorCode.ADD_INVALID_STATE, "F05 price change guard is required");
        int? revision = addendumId is { } id ? (await db.Addenda.FindAsync([id], ct))?.Revision : null;
        await guard.ValidateAsync(new(contractId, addendumId, revision, effectiveFrom,
            changes.Lines![0].Currency, changes.Lines.Select(l => new AddendumPriceChange(l.ServiceCode, l.UnitPrice!.Value, l.Currency)).ToList()), ct);
    }
}
