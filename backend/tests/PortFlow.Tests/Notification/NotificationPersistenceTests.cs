using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using NodaTime;
using PortFlow.Notification.Infrastructure;
using PortFlow.Shared.Events;
using NotificationEntity = PortFlow.Notification.Domain.Notification;

namespace PortFlow.Tests.Notification;

public sealed class NotificationPersistenceTests
{
    [Fact]
    public void ModelHasOnlyReadTimestampAndMatchesMigrationKeysAndIndexes()
    {
        using var db = new NotificationDbContext(new DbContextOptionsBuilder<NotificationDbContext>()
            .UseNpgsql("Host=localhost;Database=model_only", o => o.UseNodaTime())
            .UseSnakeCaseNamingConvention().Options);
        var entity = db.Model.FindEntityType(typeof(NotificationEntity))!;
        Assert.Equal("notification", entity.GetSchema());
        Assert.Equal("notification", entity.GetTableName());
        Assert.Null(entity.FindProperty("IsRead"));
        Assert.True(entity.FindProperty("ReadAt")!.IsNullable);
        Assert.Empty(entity.GetForeignKeys());
        Assert.Contains(entity.GetKeys(), key => key.Properties.Select(p => p.Name)
            .SequenceEqual(new[] { "RecipientUserId", "SourceEventId", "Type" }));
        Assert.Contains(entity.GetIndexes(), index => index.GetFilter() == "read_at IS NULL");
        var ddl = db.Database.GenerateCreateScript();
        Assert.Contains("source_event_id uuid NOT NULL", ddl);
        Assert.Contains("read_at timestamp with time zone", ddl);
        Assert.DoesNotContain("is_read", ddl);
    }

    [Fact]
    public void CreationUsesSourceMetadataIdentityAndStartsUnread()
    {
        var now = Instant.FromUtc(2026, 11, 17, 0, 0);
        var metadata = new EventMetadata(Guid.NewGuid(), now, Guid.NewGuid(), "actor", "correlation");
        var n = NotificationEntity.Create(Guid.NewGuid(), metadata, "test", "title", "body", null, now);
        Assert.Equal(metadata.EventId, n.SourceEventId);
        Assert.NotEqual(Guid.Empty, n.Id);
        Assert.Null(n.ReadAt);
    }
}
