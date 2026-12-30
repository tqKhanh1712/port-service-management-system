using NodaTime;
using PortFlow.Shared.Events;
using PortFlow.Shared.Id;

namespace PortFlow.Notification.Domain;

public sealed class Notification
{
    private Notification() { }

    public Guid Id { get; private set; }
    public Guid RecipientUserId { get; private set; }
    public Guid SourceEventId { get; private set; }
    public string Type { get; private set; } = null!;
    public string Title { get; private set; } = null!;
    public string Body { get; private set; } = null!;
    public string? Link { get; private set; }
    public Instant CreatedAt { get; private set; }
    public Instant? ReadAt { get; private set; }

    // Event identity is from Shared metadata, never the per-listener publication ID.
    public static Notification Create(Guid recipientUserId, EventMetadata metadata, string type,
        string title, string body, string? link, Instant createdAt) => new()
    {
        Id = UuidV7.Next(), RecipientUserId = recipientUserId, SourceEventId = metadata.EventId,
        Type = type, Title = title, Body = body, Link = link, CreatedAt = createdAt
    };
}
