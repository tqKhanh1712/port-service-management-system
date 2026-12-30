using NodaTime;

using PortFlow.Shared.Events;

namespace PortFlow.Pricing.Api;

public interface IPriceListEvent : IDomainEvent
{
    Guid PriceListId { get; }
}

[Externalized("portflow.events::pricing.submitted")]
public sealed record PriceListSubmitted(
    EventMetadata Metadata,
    Guid PriceListId,
    string Code,
    string Scope,
    Guid? ScopeId,
    string ServiceType,
    int ListVersion,
    Guid SubmitterId) : IPriceListEvent;

[Externalized("portflow.events::pricing.effective")]
public sealed record PriceListEffective(
    EventMetadata Metadata,
    Guid PriceListId,
    string Code,
    string Scope,
    Guid? ScopeId,
    string ServiceType,
    int ListVersion,
    LocalDate ValidFrom,
    LocalDate? ValidTo,
    Guid? PreviousVersionId) : IPriceListEvent;

[Externalized("portflow.events::pricing.superseded")]
public sealed record PriceListSuperseded(
    EventMetadata Metadata,
    Guid PriceListId,
    Guid SupersededById,
    LocalDate ValidTo) : IPriceListEvent;

[Externalized("portflow.events::pricing.expired")]
public sealed record PriceListExpired(
    EventMetadata Metadata,
    Guid PriceListId,
    LocalDate ValidTo) : IPriceListEvent;

[Externalized("portflow.events::pricing.expiring-soon")]
public sealed record PriceListExpiringSoon(
    EventMetadata Metadata,
    Guid PriceListId,
    string Code,
    Guid? ScopeId,
    LocalDate ValidTo,
    int DaysLeft,
    Guid? OwnerId) : IPriceListEvent;

[Externalized("portflow.events::pricing.rejected")]
public sealed record PriceListRejected(
    EventMetadata Metadata,
    Guid PriceListId,
    string? Comment) : IPriceListEvent;
