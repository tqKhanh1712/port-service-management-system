using Microsoft.AspNetCore.SignalR;
using PortFlow.Notification.Events;
using PortFlow.Shared.Messaging;

namespace PortFlow.Notification.Realtime;

public sealed class NotificationRealtimeConsumer(IHubContext<NotificationHub> hub) : IEventConsumer<NotificationCreated>
{
    public const string Queue = "q.notification-realtime";
    public Task HandleAsync(NotificationCreated e, CancellationToken ct)
    {
        if (e.NotificationId == Guid.Empty || e.RecipientUserId == Guid.Empty)
            throw new InvalidOperationException("Notification signal requires notification and recipient IDs.");
        // This is a cache invalidation hint, never a source of notification contents.
        return hub.Clients.User(e.RecipientUserId.ToString("D"))
            .SendAsync("NotificationCreated", new NotificationCreatedSignal(e.NotificationId), ct);
    }
}

public sealed record NotificationCreatedSignal(Guid NotificationId);
