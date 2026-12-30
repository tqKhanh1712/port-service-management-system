using NodaTime;
using PortFlow.Shared.Events;

namespace PortFlow.Contract.Api.Events;
[Externalized("portflow.events::contract.contract-submitted")]
public sealed record ContractSubmitted(EventMetadata Metadata, Guid ContractId, string Number, int Revision, Guid SubmitterId) : IDomainEvent;
