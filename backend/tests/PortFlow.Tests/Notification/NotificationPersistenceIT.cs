using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using Npgsql;
using PortFlow.Notification.Infrastructure;
using PortFlow.Shared.Events;
using PortFlow.Shared.Persistence;
using PortFlow.Tests.Support;
using NotificationEntity = PortFlow.Notification.Domain.Notification;

namespace PortFlow.Tests.Notification;

public sealed class NotificationPersistenceIT(IntegrationFixture fixture) : IntegrationTest(fixture)
{
    private static readonly Instant Now = Instant.FromUtc(2026, 11, 17, 0, 0);
    private static EventMetadata Metadata() => new(Guid.NewGuid(), Now, Guid.NewGuid(), "test", "test");

    [Fact]
    public async Task RetryPreservesOriginalContentIdentityAndFirstReadTime()
    {
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<NotificationStore>();
        var recipient = Guid.NewGuid(); var metadata = Metadata();
        var original = NotificationEntity.Create(recipient, metadata, "assigned", "original", "body", "/original", Now);
        Assert.True(await store.InsertAsync(original));
        Assert.Null((await store.FindAsync(recipient, original.Id))!.ReadAt);
        Assert.True(await store.MarkReadAsync(recipient, original.Id, Now));
        Assert.True(await store.MarkReadAsync(recipient, original.Id, Now + Duration.FromHours(1)));
        var retry = NotificationEntity.Create(recipient, metadata, "assigned", "replacement", "changed", null, Now + Duration.FromHours(2));
        Assert.False(await store.InsertAsync(retry));
        var persisted = (await store.FindAsync(recipient, original.Id))!;
        Assert.Equal("original", persisted.Title); Assert.Equal("body", persisted.Body);
        Assert.Equal("/original", persisted.Link); Assert.Equal(Now, persisted.CreatedAt);
        Assert.Equal(Now, persisted.ReadAt); Assert.Equal(metadata.EventId, persisted.SourceEventId);
        Assert.Null(await store.FindAsync(recipient, retry.Id));
        Assert.True(await store.InsertAsync(NotificationEntity.Create(recipient, metadata, "other-type", "title", "body", null, Now)));
        Assert.True(await store.InsertAsync(NotificationEntity.Create(recipient, Metadata(), "assigned", "title", "body", null, Now)));
    }

    [Fact]
    public async Task RecipientCannotReadOrMarkAnotherRecipientsNotification()
    {
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<NotificationStore>();
        var a = Guid.NewGuid(); var b = Guid.NewGuid(); var metadata = Metadata();
        var first = NotificationEntity.Create(a, metadata, "assigned", "a", "body", null, Now);
        var second = NotificationEntity.Create(b, metadata, "assigned", "b", "body", null, Now);
        Assert.True(await store.InsertAsync(first)); Assert.True(await store.InsertAsync(second));
        Assert.Null(await store.FindAsync(b, first.Id));
        Assert.False(await store.MarkReadAsync(b, first.Id, Now));
        Assert.Null((await store.FindAsync(a, first.Id))!.ReadAt);
        Assert.True(await store.MarkReadAsync(b, second.Id, Now));
        Assert.Null((await store.FindAsync(a, first.Id))!.ReadAt);
    }

    [Fact]
    public async Task PrimaryKeyErrorsAreNotSwallowedAndSharedTransactionRollsBack()
    {
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<NotificationStore>();
        var n = NotificationEntity.Create(Guid.NewGuid(), Metadata(), "assigned", "title", "body", null, Now);
        var tx = scope.ServiceProvider.GetRequiredService<ITransactionRunner>();
        await Assert.ThrowsAsync<InvalidOperationException>(() => tx.ExecuteAsync(async ct =>
        { Assert.True(await store.InsertAsync(n, ct)); throw new InvalidOperationException("rollback"); }));
        Assert.Null(await store.FindAsync(n.RecipientUserId, n.Id));
        Assert.True(await store.InsertAsync(n));
        var other = NotificationEntity.Create(Guid.NewGuid(), Metadata(), "assigned", "title", "body", null, Now);
        typeof(NotificationEntity).GetProperty(nameof(NotificationEntity.Id))!.SetValue(other, n.Id);
        var error = await Assert.ThrowsAsync<PostgresException>(() => store.InsertAsync(other));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, error.SqlState);
    }
}
