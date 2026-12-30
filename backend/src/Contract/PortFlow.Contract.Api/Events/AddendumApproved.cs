using NodaTime;
using PortFlow.Shared.Events;

namespace PortFlow.Contract.Api.Events;
[Externalized("portflow.events::contract.addendum-approved")]
public sealed record AddendumApproved(EventMetadata Metadata, Guid AddendumId, Guid ContractId, string Number, string Type) : IDomainEvent;
