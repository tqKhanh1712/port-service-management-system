namespace PortFlow.Shared.Audit;

[AttributeUsage(AttributeTargets.Class)]
public sealed class AuditedAttribute(string entityType) : Attribute
{
    public string EntityType { get; } = entityType;
}

[AttributeUsage(AttributeTargets.Property)]
public sealed class AuditIgnoreAttribute : Attribute { }

[AttributeUsage(AttributeTargets.Class)]
public sealed class AuditRootAttribute(string type, string idProperty) : Attribute
{
    public string Type { get; } = type;
    public string IdProperty { get; } = idProperty;
}
public enum AuditKind { BUSINESS, TECHNICAL, SECURITY }

public sealed record AuditRecord(
    AuditKind Kind, Guid? ActorId, string ActorNameSnapshot,
    string EntityType, Guid EntityId, string RootType, Guid RootId, string Action,
    string? FromStatus = null, string? ToStatus = null, string? Note = null,
    string? CorrelationId = null, object? Before = null, object? After = null,
    object? Payload = null, Guid? OnBehalfOf = null, Guid? SourceEventId = null);
public interface IAuditAppender
{
    Task AppendAsync(AuditRecord record, CancellationToken ct = default);
}
