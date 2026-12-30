using NodaTime;
using PortFlow.Shared.Events;

namespace PortFlow.Contract.Api.Events;
[Externalized("portflow.events::contract.contract-activated")]
public sealed record ContractActivated(EventMetadata Metadata, Guid ContractId, string Number, Guid CustomerId, LocalDate EffectiveFrom, string Reason) : IDomainEvent;
