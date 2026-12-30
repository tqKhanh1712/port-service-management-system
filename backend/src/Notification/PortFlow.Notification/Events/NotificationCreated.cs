using PortFlow.Shared.Events;

namespace PortFlow.Notification.Events;

[Externalized("portflow.events::notification.created", Mandatory = true)]
public sealed record NotificationCreated(EventMetadata Metadata, Guid NotificationId, Guid RecipientUserId) : IDomainEvent;
