using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PortFlow.Notification.Infrastructure;
using PortFlow.Shared.Security;
using PortFlow.Shared.Web;
using PortFlow.Shared.Time;
using PortFlow.Shared.Domain;

namespace PortFlow.Notification.Web;

[ApiController]
[Authorize]
[Route("api/v1/notifications")]
public sealed class NotificationsController(NotificationStore store, ICurrentUserProvider users, IBusinessClock clock) : ControllerBase
{
    [HttpGet]
    public Task<PageResponse<NotificationItem>> List([FromQuery] int page = 0, [FromQuery] int size = 20,
        [FromQuery] bool unreadOnly = false, [FromQuery] string? filter = null)
    {
        // Explicit filter takes precedence over the legacy flag.
        var readFilter = filter?.ToLowerInvariant() switch
        {
            "all" => NotificationReadFilter.All,
            "unread" => NotificationReadFilter.Unread,
            "read" => NotificationReadFilter.Read,
            null when !Request.Query.ContainsKey("filter") =>
                unreadOnly ? NotificationReadFilter.Unread : NotificationReadFilter.All,
            _ => throw new DomainException(SysErrorCode.SYS_VALIDATION, "filter must be all, unread or read")
        };

        return store.ListAsync(users.Current().Id, readFilter, Math.Max(page, 0), Math.Clamp(size, 1, 100),
            HttpContext.RequestAborted);
    }

    [HttpGet("unread-count")]
    public async Task<UnreadCountResponse> UnreadCount() =>
        new(await store.UnreadCountAsync(users.Current().Id, HttpContext.RequestAborted));

    [HttpPut("{id:guid}/read")]
    public async Task<IActionResult> MarkRead(Guid id)
    {
        if (!await store.MarkReadAsync(users.Current().Id, id, clock.Now(), HttpContext.RequestAborted))
            throw new DomainException(SysErrorCode.SYS_NOT_FOUND, "Notification not found");
        return NoContent();
    }

    [HttpPut("read-all")]
    public async Task<IActionResult> ReadAll()
    {
        await store.MarkAllReadAsync(users.Current().Id, clock.Now(), HttpContext.RequestAborted);
        return NoContent();
    }

    public sealed record UnreadCountResponse(long Count);
}
