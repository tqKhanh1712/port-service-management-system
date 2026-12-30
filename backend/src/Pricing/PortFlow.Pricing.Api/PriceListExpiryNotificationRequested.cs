using NodaTime;
using PortFlow.Shared.Events;

namespace PortFlow.Pricing.Api;

/// <summary>In-process delivery request with the recipient snapshot for an expiry notice.</summary>
public sealed record PriceListExpiryNotificationRequested(
    EventMetadata Metadata,
    Guid PriceListId,
    string Code,
    LocalDate ValidTo,
    int DaysLeft,
    int ReminderThreshold,
    IReadOnlyList<Guid> RecipientUserIds) : IDomainEvent;
