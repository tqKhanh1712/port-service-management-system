using System.Text.Json.Serialization;
using NodaTime;
using PortFlow.Shared.Events;

namespace PortFlow.Notification.Events;

public sealed record ContractExpiringSoon(
    EventMetadata Metadata,
    Guid ContractId,
    string ContractNumber,
    LocalDate EffectiveTo,
    int ReminderThreshold,
    Guid OwnerId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? DaysLeft = null) : IDomainEvent;
