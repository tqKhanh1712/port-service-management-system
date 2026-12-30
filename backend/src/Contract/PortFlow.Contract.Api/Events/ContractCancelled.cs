using NodaTime;
using PortFlow.Shared.Events;

namespace PortFlow.Contract.Api.Events;
[Externalized("portflow.events::contract.contract-cancelled")]
public sealed record ContractCancelled(EventMetadata Metadata, Guid ContractId, string Number, string Reason, Guid ActorId) : IDomainEvent;
