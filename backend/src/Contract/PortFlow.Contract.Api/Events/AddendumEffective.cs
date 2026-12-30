using NodaTime;
using PortFlow.Shared.Events;

namespace PortFlow.Contract.Api.Events;
[Externalized("portflow.events::contract.addendum-effective")]
public sealed record AddendumEffective(EventMetadata Metadata, Guid AddendumId, Guid ContractId, string AddendumNumber, string Type, LocalDate EffectiveFrom, IReadOnlyList<PriceChangeLine> PriceChanges, LocalDate? NewEffectiveTo) : IDomainEvent;
public sealed record PriceChangeLine(string ServiceCode, decimal UnitPrice, string Currency);
