using Dapper;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Web;
using NotificationEntity = PortFlow.Notification.Domain.Notification;

namespace PortFlow.Notification.Infrastructure;

public enum NotificationReadFilter { All, Unread, Read }

public sealed class NotificationStore(DbSession session, NotificationDbContext db)
{
    // Specific conflict target: unrelated uniqueness/DB errors must propagate.
    // Uses the caller's Shared transaction when present; never acknowledges an event here.
    public async Task<bool> InsertAsync(NotificationEntity notification, CancellationToken ct = default)
    {
        var connection = await session.OpenAsync(ct);
        return await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO notification.notification
                (id, recipient_user_id, source_event_id, type, title, body, link, created_at)
            VALUES (@Id, @RecipientUserId, @SourceEventId, @Type, @Title, @Body, @Link, @CreatedAt)
            ON CONFLICT ON CONSTRAINT uq_notification_recipient_event_type DO NOTHING
            """, notification, session.Transaction, cancellationToken: ct)) == 1;
    }

    public async Task<PageResponse<NotificationItem>> ListAsync(Guid recipientUserId, NotificationReadFilter filter,
        int page, int size, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(page);
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 1);
        var query = db.Notifications.AsNoTracking().Where(n => n.RecipientUserId == recipientUserId);
        var unreadOnly = filter == NotificationReadFilter.Unread;
        var readOnly = filter == NotificationReadFilter.Read;
        if (unreadOnly) query = query.Where(n => n.ReadAt == null);
        if (readOnly) query = query.Where(n => n.ReadAt != null);
        var total = await query.LongCountAsync(ct);
        // PostgreSQL OFFSET accepts bigint; avoid overflowing page * size.
        var offset = (long)page * size;
        var rows = await db.Notifications.FromSqlInterpolated($"""
            SELECT * FROM notification.notification
            WHERE recipient_user_id = {recipientUserId} AND (NOT {unreadOnly} OR read_at IS NULL)
              AND (NOT {readOnly} OR read_at IS NOT NULL)
            ORDER BY created_at DESC, id DESC LIMIT {size} OFFSET {offset}
            """).AsNoTracking().ToListAsync(ct);
        return new(rows.Select(n => new NotificationItem(n.Id, n.Type, n.Title, n.Body, n.Link,
            n.CreatedAt, n.ReadAt)).ToList(), total, page, size);
    }

    public Task<long> UnreadCountAsync(Guid recipientUserId, CancellationToken ct = default) =>
        db.Notifications.LongCountAsync(n => n.RecipientUserId == recipientUserId && n.ReadAt == null, ct);

    // One UPDATE: only unread rows visible to this statement's PostgreSQL snapshot
    // are eligible. Inserts committed after that snapshot stay unread, even if backdated.
    public async Task MarkAllReadAsync(Guid recipientUserId, Instant readAt, CancellationToken ct = default)
    {
        var connection = await session.OpenAsync(ct);
        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE notification.notification SET read_at = @readAt
            WHERE recipient_user_id = @recipientUserId AND read_at IS NULL
            """, new { recipientUserId, readAt }, session.Transaction, cancellationToken: ct));
    }

    public Task<NotificationEntity?> FindAsync(Guid recipientUserId, Guid id, CancellationToken ct = default) =>
        db.Notifications.AsNoTracking().SingleOrDefaultAsync(n => n.Id == id && n.RecipientUserId == recipientUserId, ct);

    public async Task<bool> MarkReadAsync(Guid recipientUserId, Guid id, Instant readAt, CancellationToken ct = default)
    {
        var connection = await session.OpenAsync(ct);
        return await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE notification.notification SET read_at = COALESCE(read_at, @readAt)
            WHERE id = @id AND recipient_user_id = @recipientUserId
            """, new { recipientUserId, id, readAt }, session.Transaction, cancellationToken: ct)) == 1;
    }
}

public sealed record NotificationItem(Guid Id, string Type, string Title, string Body, string? Link,
    Instant CreatedAt, Instant? ReadAt);
