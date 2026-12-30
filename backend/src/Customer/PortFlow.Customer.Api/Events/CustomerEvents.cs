using PortFlow.Shared.Events;

namespace PortFlow.Customer.Api.Events;

// Snapshots are captured at write time; consumers must not reconstruct history from the current customer.
[Externalized("portflow.events::customer.created")]
public sealed record CustomerCreated(EventMetadata Metadata, Guid CustomerId, string Code, string Name,
    CustomerSnapshot Snapshot) : IDomainEvent;

[Externalized("portflow.events::customer.updated")]
public sealed record CustomerUpdated(EventMetadata Metadata, Guid CustomerId, IReadOnlyList<string> ChangedFields,
    CustomerSnapshot Before, CustomerSnapshot After) : IDomainEvent;

[Externalized("portflow.events::customer.suspended")]
public sealed record CustomerSuspended(EventMetadata Metadata, Guid CustomerId, string Code, string Reason,
    CustomerSnapshot? Before = null, CustomerSnapshot? After = null) : IDomainEvent;

[Externalized("portflow.events::customer.reactivated")]
public sealed record CustomerReactivated(EventMetadata Metadata, Guid CustomerId, string Reason,
    CustomerSnapshot Before, CustomerSnapshot After) : IDomainEvent;
