using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace PortFlow.Notification.Realtime;

[Authorize]
public sealed class NotificationHub : Hub
{
    public const string Path = "/api/v1/notifications/hub";
}

public sealed class NotificationUserIdProvider : IUserIdProvider
{
    public string? GetUserId(HubConnectionContext connection) =>
        connection.User?.Identity?.IsAuthenticated == true &&
        Guid.TryParse(connection.User.FindFirst("sub")?.Value, out var id) && id != Guid.Empty
            ? id.ToString("D") : null;
}
