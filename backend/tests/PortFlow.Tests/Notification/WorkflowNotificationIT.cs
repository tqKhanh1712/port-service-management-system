using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using PortFlow.Notification.Application;
using PortFlow.Notification.Infrastructure;
using PortFlow.Shared.Events;
using PortFlow.Shared.Persistence;
using PortFlow.Tests.Support;
using PortFlow.Workflow.Api;
using PortFlow.Workflow.Api.Events;

namespace PortFlow.Tests.Notification;

public sealed class WorkflowNotificationIT(IntegrationFixture fixture) : IntegrationTest(fixture)
{
    private static EventMetadata Metadata() => new(Guid.NewGuid(), Instant.FromUtc(2026, 11, 17, 0, 0), Guid.NewGuid(), "test", "test");
    private async Task Publish(IDomainEvent e)
    {
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITransactionRunner>().ExecuteAsync(ct =>
            scope.ServiceProvider.GetRequiredService<DomainEventPublisher>().PublishAsync(e, ct));
    }
    private Task<long> Rows(Guid eventId) => CountAsync("SELECT count(*) FROM notification.notification WHERE source_event_id=@eventId", new { eventId });

    [Theory]
    [InlineData("CONTRACT", "Hợp đồng")]
    [InlineData("contract", "Hợp đồng")]
    [InlineData("ADDENDUM", "Phụ lục")]
    [InlineData("aDdEnDuM", "Phụ lục")]
    [InlineData("PRICE_LIST", "Bảng giá")]
    [InlineData("price_list", "Bảng giá")]
    [InlineData(" CONTRACT ", "Hợp đồng")]
    [InlineData("DEMO", "Hồ sơ")]
    [InlineData("UNKNOWN", "Hồ sơ")]
    [InlineData("TEST/TYPE", "Hồ sơ")]
    public async Task AllWorkflowEventsUseExactVietnameseText(string documentType, string label)
    {
        var assignee = Guid.NewGuid();
        var submitter = Guid.NewGuid();
        var document = Guid.NewGuid();
        var instance = Guid.NewGuid();
        IDomainEvent[] events = [
            new StepAssigned(Metadata(), instance, documentType, document, 1, 1, "Review", [assignee], null, submitter, DocumentSummary.Empty()),
            new DocumentApproved(Metadata(), instance, documentType, document, submitter, false, DocumentSummary.Empty()),
            new DocumentRejected(Metadata(), instance, documentType, document, submitter, assignee, "private comment", DocumentSummary.Empty()),
            new RevisionRequested(Metadata(), instance, documentType, document, submitter, assignee, 1, "private comment", DocumentSummary.Empty())];
        var expected = new[]
        {
            (Type: "workflow.StepAssigned", Title: $"{label} cần phê duyệt", Body: $"Có {label.ToLowerInvariant()} đang chờ bạn phê duyệt.", Recipient: assignee),
            (Type: "workflow.DocumentApproved", Title: $"{label} đã được phê duyệt", Body: $"{label} của bạn đã được phê duyệt.", Recipient: submitter),
            (Type: "workflow.DocumentRejected", Title: $"{label} bị từ chối", Body: $"{label} của bạn đã bị từ chối.", Recipient: submitter),
            (Type: "workflow.RevisionRequested", Title: $"{label} cần chỉnh sửa", Body: $"{label} của bạn cần được chỉnh sửa.", Recipient: submitter)
        };

        await using var scope = Fixture.App.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        foreach (var e in events)
        {
            switch (e)
            {
                case StepAssigned step:
                    await services.GetRequiredService<StepAssignedNotificationHandler>().HandleAsync(step, default);
                    break;
                case DocumentApproved approved:
                    await services.GetRequiredService<DocumentApprovedNotificationHandler>().HandleAsync(approved, default);
                    break;
                case DocumentRejected rejected:
                    await services.GetRequiredService<DocumentRejectedNotificationHandler>().HandleAsync(rejected, default);
                    break;
                case RevisionRequested revision:
                    await services.GetRequiredService<RevisionRequestedNotificationHandler>().HandleAsync(revision, default);
                    break;
            }
        }

        for (var i = 0; i < events.Length; i++)
        {
            var message = expected[i];
            var eventId = events[i].Metadata.EventId;
            Assert.Equal(1, await Rows(eventId));
            Assert.Equal(1, await CountAsync("""
                SELECT count(*) FROM notification.notification
                WHERE source_event_id=@eventId AND recipient_user_id=@recipient
                  AND type=@type AND title=@title AND body=@body AND link=@link
                """, new
            {
                eventId,
                recipient = message.Recipient,
                type = message.Type,
                title = message.Title,
                body = message.Body,
                link = $"/review/{Uri.EscapeDataString(documentType)}/{document:D}"
            }));
        }

        await ExecuteAsync("UPDATE notification.notification SET read_at='2026-11-17T00:00:00Z' WHERE source_event_id=@eventId",
            new { eventId = events[0].Metadata.EventId });
        await services.GetRequiredService<StepAssignedNotificationHandler>().HandleAsync((StepAssigned)events[0], default);
        Assert.Equal(1, await Rows(events[0].Metadata.EventId));
        Assert.Equal(1, await CountAsync("""
            SELECT count(*) FROM notification.notification
            WHERE source_event_id=@eventId AND read_at='2026-11-17T00:00:00Z'
            """, new { eventId = events[0].Metadata.EventId }));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t ")]
    public async Task NullOrBlankDocumentTypeKeepsExistingValidation(string? documentType)
    {
        var e = new DocumentApproved(Metadata(), Guid.NewGuid(), documentType!, Guid.NewGuid(), Guid.NewGuid(), false, DocumentSummary.Empty());
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scope.ServiceProvider.GetRequiredService<DocumentApprovedNotificationHandler>().HandleAsync(e, default));
        Assert.Equal(0, await Rows(e.Metadata.EventId));
    }

    [Fact]
    public async Task SharedDeliveryMapsAllEventsAndRetriesPreserveReadState()
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid(); var submitter = Guid.NewGuid();
        var document = Guid.NewGuid(); var instance = Guid.NewGuid();
        IDomainEvent[] events = [
            new StepAssigned(Metadata(), instance, "TEST/TYPE", document, 1, 1, "Review", new[] { a, b, a }, null, submitter, DocumentSummary.Empty()),
            new DocumentApproved(Metadata(), instance, "TEST/TYPE", document, submitter, false, DocumentSummary.Empty()),
            new DocumentRejected(Metadata(), instance, "TEST/TYPE", document, submitter, a, "private comment", DocumentSummary.Empty()),
            new RevisionRequested(Metadata(), instance, "TEST/TYPE", document, submitter, a, 1, "private comment", DocumentSummary.Empty())];
        foreach (var e in events) await Publish(e);
        for (int i = 0; i < events.Length; i++)
        {
            var e = events[i]; var expected = i == 0 ? new[] { a, b } : new[] { submitter };
            await Eventually.UntilAsync(async () => await Rows(e.Metadata.EventId) == expected.Length, TimeSpan.FromSeconds(15));
            var recipients = await ListAsync<Guid>("SELECT recipient_user_id FROM notification.notification WHERE source_event_id=@id", new { id = e.Metadata.EventId });
            Assert.Equal(expected.Order(), recipients.Order());
            Assert.Equal(0, await CountAsync("SELECT count(*) FROM notification.notification WHERE source_event_id=@id AND (body LIKE '%private comment%' OR link <> @link)",
                new { id = e.Metadata.EventId, link = $"/review/TEST%2FTYPE/{document:D}" }));
        }
        await ExecuteAsync("UPDATE notification.notification SET read_at='2026-11-17T00:00:00Z' WHERE source_event_id=@id", new { id = events[0].Metadata.EventId });
        foreach (var e in events) await Publish(e);
        foreach (var e in events)
            await Eventually.UntilAsync(async () => await CountAsync("SELECT count(*) FROM shared.event_publication WHERE serialized_event LIKE @id AND listener_id LIKE '%NotificationHandler' AND completion_date IS NULL", new { id = "%" + e.Metadata.EventId + "%" }) == 0, TimeSpan.FromSeconds(15));
        Assert.Equal(2, await Rows(events[0].Metadata.EventId));
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM notification.notification WHERE source_event_id=@id AND read_at='2026-11-17T00:00:00Z'", new { id = events[0].Metadata.EventId }));
        foreach (var e in events.Skip(1)) Assert.Equal(1, await Rows(e.Metadata.EventId));
    }

    [Fact]
    public async Task MultiRecipientFailureRollsBackAndRetryCommitsAllRecipients()
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid();
        var e = new StepAssigned(Metadata(), Guid.NewGuid(), "TEST", Guid.NewGuid(), 1, 1, "Review", new[] { a, b }, null, Guid.NewGuid(), DocumentSummary.Empty());
        await using (var scope = Fixture.App.Services.CreateAsyncScope())
        {
            var handler = scope.ServiceProvider.GetRequiredService<StepAssignedNotificationHandler>();
            await Assert.ThrowsAsync<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<ITransactionRunner>().ExecuteAsync(async ct =>
            { await handler.HandleAsync(e, ct); throw new InvalidOperationException("Simulated listener transaction failure before completion"); }));
        }
        Assert.Equal(0, await Rows(e.Metadata.EventId));
        await Publish(e);
        await Eventually.UntilAsync(async () => await Rows(e.Metadata.EventId) == 2, TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task MissingRecipientFailsWithoutPartialNotifications()
    {
        var e = new StepAssigned(Metadata(), Guid.NewGuid(), "TEST", Guid.NewGuid(), 1, 1, "Review", new[] { Guid.NewGuid(), Guid.Empty }, null, Guid.NewGuid(), DocumentSummary.Empty());
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        await Assert.ThrowsAsync<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<StepAssignedNotificationHandler>().HandleAsync(e, default));
        Assert.Equal(0, await Rows(e.Metadata.EventId));
        await Assert.ThrowsAsync<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<DocumentApprovedNotificationHandler>().HandleAsync(
            new DocumentApproved(Metadata(), Guid.NewGuid(), "TEST", Guid.NewGuid(), Guid.Empty, false, DocumentSummary.Empty()), default));
    }

    [Fact]
    public async Task StepOverdueNotifiesAssigneesWithReviewLinkAndPreservesReadStateOnRetry()
    {
        var assigneeA = Guid.NewGuid();
        var assigneeB = Guid.NewGuid();
        var document = Guid.NewGuid();
        var e = new StepOverdue(Metadata(), Guid.NewGuid(), Guid.NewGuid(), "Trưởng phòng Kinh doanh",
            [assigneeA, assigneeB, assigneeA], Instant.FromUtc(2026, 11, 16, 12, 0), "CONTRACT", document);

        await using var scope = Fixture.App.Services.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetRequiredService<StepOverdueNotificationHandler>();
        await handler.HandleAsync(e, default);

        Assert.Equal(2, await Rows(e.Metadata.EventId));
        Assert.Equal(2, await CountAsync("""
            SELECT count(*) FROM notification.notification
            WHERE source_event_id=@eventId
              AND type='workflow.StepOverdue'
              AND title='Hợp đồng quá hạn phê duyệt'
              AND body='Bước "Trưởng phòng Kinh doanh" của hợp đồng đang chờ bạn phê duyệt đã quá hạn SLA.'
              AND link=@link
            """, new { eventId = e.Metadata.EventId, link = $"/review/CONTRACT/{document:D}" }));

        await ExecuteAsync("UPDATE notification.notification SET read_at='2026-11-17T00:00:00Z' WHERE source_event_id=@eventId",
            new { eventId = e.Metadata.EventId });
        await handler.HandleAsync(e, default);
        Assert.Equal(2, await Rows(e.Metadata.EventId));
        Assert.Equal(2, await CountAsync("""
            SELECT count(*) FROM notification.notification
            WHERE source_event_id=@eventId AND read_at='2026-11-17T00:00:00Z'
            """, new { eventId = e.Metadata.EventId }));
    }
}
