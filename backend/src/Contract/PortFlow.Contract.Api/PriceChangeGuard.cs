using NodaTime;

namespace PortFlow.Contract.Api;

public sealed record ContractPriceChangeRequest(Guid ContractId, Guid? AddendumId, int? Revision,
    LocalDate EffectiveFrom, string Currency, IReadOnlyList<AddendumPriceChange> Lines);

/// <summary>F05 validates pricing rules without reserving a price chain. Apply must revalidate under lock.
/// Failures use typed DomainException error codes; cancellation and dependency failures propagate.</summary>
public interface IContractPriceChangeGuard
{
    Task ValidateAsync(ContractPriceChangeRequest request, CancellationToken ct = default);
}
