using NodaTime;
using PortFlow.Shared.Events;

namespace PortFlow.Contract.Api.Events;
[Externalized("portflow.events::contract.addendum-submitted")]
public sealed record AddendumSubmitted(EventMetadata Metadata, Guid AddendumId, Guid ContractId, string Number, string Type, int Revision) : IDomainEvent;
