using NodaTime;
using PortFlow.Shared.Events;

namespace PortFlow.Contract.Api.Events;
[Externalized("portflow.events::contract.contract-expired")]
public sealed record ContractExpired(EventMetadata Metadata, Guid ContractId, string Number, LocalDate EffectiveTo) : IDomainEvent;
