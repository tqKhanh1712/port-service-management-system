using NodaTime;

using PortFlow.Shared.Events;

namespace PortFlow.Contract.Api;

public sealed record AddendumPriceChange(string ServiceCode, decimal UnitPrice, string Currency);

[Externalized("portflow.events::contract.addendum-effective")]
public sealed record AddendumEffective(
    EventMetadata Metadata,
    Guid AddendumId,
    Guid ContractId,
    LocalDate EffectiveFrom,
    IReadOnlyList<AddendumPriceChange> PriceChanges) : IDomainEvent;

public sealed class PriceAddendum
{
    public Guid Id { get; set; }
    public Guid ContractId { get; set; }
    public string Number { get; set; } = "";
    public LocalDate EffectiveFrom { get; set; }
    public string Status { get; set; } = "";
    public string ChangesJson { get; set; } = "{}";
    public Guid OwnerDepartmentId { get; set; }
    public IReadOnlyList<AddendumPriceChange> Lines { get; set; } = [];
}

public interface IPriceAddendumQuery
{
    Task<IReadOnlyList<PriceAddendum>> ForContractAsync(Guid contractId, CancellationToken ct = default);

    Task<PriceAddendum?> FindAsync(Guid id, CancellationToken ct = default);

    /// <summary>Publishes only already APPROVED and due PRICE_CHANGE addenda. Approval remains F04's responsibility.</summary>
    Task ApplyAsync(Guid id, CancellationToken ct = default);
}
