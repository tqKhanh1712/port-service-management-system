using NodaTime;

using PortFlow.Contract.Api;
using PortFlow.Identity.Api;
using PortFlow.Pricing.Api;
using PortFlow.Pricing.Infrastructure;
using PortFlow.Shared.Events;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Security;
using PortFlow.Workflow.Api.Events;

namespace PortFlow.Pricing.Application;

/// <summary>
/// Persists user-targeted notifications after transaction commit via the durable domain event registry.
/// </summary>
public sealed class PricingNotifications(
    PricingStore db,
    IUserDirectory users,
    ICurrentUserProvider current,
    ITransactionRunner tx,
    PriceListExpiryRecipients expiryRecipients) : IDomainEventListener<IPriceListEvent>
{
    private sealed record NoticeTarget(Guid Id, string Code, string Name, int ListVersion, Guid? ScopeId, Guid? OwnerDepartmentId, Guid? CreatedBy);

    public sealed record NotificationRow(
        Guid Id,
        string Title,
        string Body,
        string Href,
        Instant CreatedAt,
        Instant? ReadAt);

    public async Task HandleAsync(IPriceListEvent e, CancellationToken cancellationToken)
    {
        var p = await LoadTargetAsync(e.PriceListId, cancellationToken);
        if (p is null)
            return;

        IReadOnlyList<Guid> recipients = e is PriceListExpiringSoon
            ? await expiryRecipients.ResolveAsync(p.CreatedBy, p.OwnerDepartmentId, cancellationToken)
            : p.CreatedBy is { } owner ? [owner] : [];

        var (title, body) = e switch
        {
            PriceListSubmitted => ("Bảng giá được gửi duyệt", $"{p.Code}: {p.Name}"),
            PriceListEffective => ("Bảng giá đã có hiệu lực", $"{p.Code} · phiên bản {p.ListVersion}"),
            PriceListSuperseded => ("Bảng giá được thay thế", p.Code),
            PriceListExpired => ("Bảng giá hết hiệu lực", p.Code),
            PriceListRejected rejected => ("Bảng giá bị từ chối", $"{p.Code}: {rejected.Comment}"),
            PriceListExpiringSoon soon => ("Bảng giá sắp hết hạn", $"{p.Code} hết hạn sau {soon.DaysLeft} ngày ({soon.ValidTo:dd/MM/yyyy})."),
            _ => ("Cập nhật bảng giá", p.Code),
        };

        foreach (var userId in recipients)
            await AddAsync(e.Metadata.EventId, userId, e.GetType().Name, title, body, $"/pricing/{p.Id}", cancellationToken);
    }

    public async Task WorkflowNoticeAsync(
        Guid eventId,
        Guid priceListId,
        IEnumerable<Guid> recipients,
        string kind,
        string title,
        string? comment,
        CancellationToken ct)
    {
        var p = await LoadTargetAsync(priceListId, ct);
        if (p is null)
            return;

        foreach (var userId in recipients.Distinct())
            await AddAsync(eventId, userId, kind, title, $"{p.Code}: {comment ?? p.Name}", $"/pricing/{p.Id}", ct);
    }

    public async Task AddendumIssueAsync(AddendumEffective e, string code, string detail, CancellationToken ct)
    {
        var source = await db.QueryAsync<Guid>(
            "SELECT created_by FROM contract.addendum WHERE id = @AddendumId",
            new { e.AddendumId },
            ct);
        var admins = (await users.FindActiveByRoleAsync("ADMIN", ct)).Select(u => u.Id).ToHashSet();
        var recipients = admins.Concat(source).Distinct();

        foreach (var id in recipients)
        {
            await AddAsync(
                e.Metadata.EventId,
                id,
                "AddendumPriceIssue",
                "Phụ lục đổi giá cần xử lý",
                $"Phụ lục {e.AddendumId}: {code}: {detail}",
                admins.Contains(id) ? "/admin/outbox" : $"/pricing/addenda?contractId={e.ContractId}",
                ct);
        }
    }

    public async Task<object> ListAsync(CancellationToken ct = default)
    {
        var userId = current.Current().Id;
        var items = await db.QueryAsync<NotificationRow>(@"
            SELECT id, title, body, href, created_at AS CreatedAt, read_at AS ReadAt
            FROM pricing.notification
            WHERE user_id = @userId
            ORDER BY created_at DESC, id DESC
            LIMIT 30",
            new { userId },
            ct);
        var unread = (await db.QueryAsync<long>(
            "SELECT count(*) FROM pricing.notification WHERE user_id = @userId AND read_at IS NULL",
            new { userId },
            ct)).Single();
        return new { items, unread };
    }

    public Task<int> MarkReadAsync(Guid id, CancellationToken ct = default) =>
        tx.ExecuteAsync(token => db.ExecuteAsync(
            "UPDATE pricing.notification SET read_at = coalesce(read_at, now()) WHERE id = @id AND user_id = @userId",
            new { id, userId = current.Current().Id },
            token), ct);

    private Task<NoticeTarget?> LoadTargetAsync(Guid id, CancellationToken ct) =>
        db.QuerySingleOrDefaultAsync<NoticeTarget>(@"
            SELECT id, code, name, list_version AS ListVersion, scope_id AS ScopeId,
                   owner_department_id AS OwnerDepartmentId, created_by AS CreatedBy
            FROM pricing.price_list
            WHERE id = @id",
            new { id },
            ct);

    private Task<int> AddAsync(
        Guid eventId,
        Guid userId,
        string kind,
        string title,
        string body,
        string href,
        CancellationToken ct) =>
        db.ExecuteAsync(@"
            INSERT INTO pricing.notification(id, event_id, user_id, kind, title, body, href)
            VALUES(@id, @eventId, @userId, @kind, @title, @body, @href)
            ON CONFLICT(event_id, user_id) DO NOTHING",
            new { id = Guid.CreateVersion7(), eventId, userId, kind, title, body, href },
            ct);
}

public sealed class PricingStepNotifications(PricingNotifications notifications) : IDomainEventListener<StepAssigned>
{
    public Task HandleAsync(StepAssigned e, CancellationToken ct) =>
        e.DocumentType != "PRICE_LIST"
            ? Task.CompletedTask
            : notifications.WorkflowNoticeAsync(
                e.Metadata.EventId, e.DocumentId, e.AssigneeIds, nameof(StepAssigned), "Bảng giá cần phê duyệt", e.StepName, ct);
}

public sealed class PricingRevisionNotifications(PricingNotifications notifications) : IDomainEventListener<RevisionRequested>
{
    public Task HandleAsync(RevisionRequested e, CancellationToken ct) =>
        e.DocumentType != "PRICE_LIST"
            ? Task.CompletedTask
            : notifications.WorkflowNoticeAsync(
                e.Metadata.EventId, e.DocumentId, [e.SubmitterId], nameof(RevisionRequested), "Bảng giá cần chỉnh sửa", e.Comment, ct);
}

public sealed class PricingApprovedNotifications(PricingNotifications notifications) : IDomainEventListener<DocumentApproved>
{
    public Task HandleAsync(DocumentApproved e, CancellationToken ct) =>
        e.DocumentType != "PRICE_LIST"
            ? Task.CompletedTask
            : notifications.WorkflowNoticeAsync(
                e.Metadata.EventId, e.DocumentId, [e.SubmitterId], nameof(DocumentApproved), "Bảng giá đã được duyệt", null, ct);
}
