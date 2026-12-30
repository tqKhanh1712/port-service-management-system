using NodaTime;
using PortFlow.Shared.Events;

namespace PortFlow.Contract.Api.Events;
[Externalized("portflow.events::contract.contract-approved")]
public sealed record ContractApproved(EventMetadata Metadata, Guid ContractId, string Number, bool RequiresESign) : IDomainEvent;
