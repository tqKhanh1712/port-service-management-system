using PortFlow.Shared.Audit;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using PortFlow.Shared.Config;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Security;

namespace PortFlow.Audit;

public sealed class AuditEntry
{
    public long Id { get; set; } public DateTimeOffset OccurredAt { get; set; } public AuditKind Kind { get; set; }
    public Guid? ActorId { get; set; } public string ActorNameSnapshot { get; set; } = "Hệ thống";
    public Guid? OnBehalfOf { get; set; } public string EntityType { get; set; } = ""; public Guid EntityId { get; set; }
    public string RootType { get; set; } = ""; public Guid RootId { get; set; } public string Action { get; set; } = "";
    public string? FromStatus { get; set; } public string? ToStatus { get; set; } public string? Note { get; set; }
    public string? CorrelationId { get; set; } public string? Before { get; set; } public string? After { get; set; }
    public string? Payload { get; set; } public string PrevHash { get; set; } = new('0', 64); public string Hash { get; set; } = "";
}
public sealed class AuditDbContext(DbContextOptions<AuditDbContext> options) : DbContext(options)
{
    public DbSet<AuditEntry> Entries => Set<AuditEntry>();
    protected override void OnModelCreating(ModelBuilder b)
    {
        b.HasDefaultSchema("audit"); b.Entity<AuditEntry>(e => { e.ToTable("audit_entry"); e.HasKey(x=>new { x.Id, x.OccurredAt }); e.Property(x=>x.Kind).HasConversion<string>(); e.Property(x=>x.PrevHash).HasMaxLength(64).IsFixedLength(); e.Property(x=>x.Hash).HasMaxLength(64).IsFixedLength(); e.Property(x=>x.Before).HasColumnType("jsonb"); e.Property(x=>x.After).HasColumnType("jsonb"); e.Property(x=>x.Payload).HasColumnType("jsonb"); e.HasIndex(x=>new{x.RootType,x.RootId,x.OccurredAt}); e.HasIndex(x=>new{x.EntityType,x.EntityId,x.OccurredAt}); });
    }
}
public sealed class AuditAppender(AuditDbContext db, ITransactionRunner tx, DbSession session) : IAuditAppender
{
    public Task AppendAsync(AuditRecord record, CancellationToken ct = default) => tx.ExecuteAsync(async token =>
    {
        var transaction = session.Transaction
            ?? (Npgsql.NpgsqlTransaction?)db.Database.CurrentTransaction?.GetDbTransaction()
            ?? throw new InvalidOperationException("Audit append requires an active transaction");
        if (db.Database.CurrentTransaction is null)
        {
            await db.Database.UseTransactionAsync(transaction, token);
        }
        var connection = session.Connection;
        await using (var lockCommand = connection.CreateCommand())
        {
            lockCommand.Transaction = transaction;
            lockCommand.CommandText = "SELECT pg_advisory_xact_lock(hashtext('audit_chain'))";
            await lockCommand.ExecuteScalarAsync(token);
        }
        if (record.SourceEventId is { } sourceEventId)
        {
            await using var duplicateCheck = connection.CreateCommand();
            duplicateCheck.Transaction = transaction;
            duplicateCheck.CommandText = "SELECT EXISTS (SELECT 1 FROM audit.audit_entry WHERE payload->>'sourceEventId' = @eventId)";
            var eventParameter = duplicateCheck.CreateParameter();
            eventParameter.ParameterName = "eventId";
            eventParameter.Value = sourceEventId.ToString("D");
            duplicateCheck.Parameters.Add(eventParameter);
            if (Convert.ToBoolean(await duplicateCheck.ExecuteScalarAsync(token), System.Globalization.CultureInfo.InvariantCulture))
                return;
        }
        long id;
        await using (var sequenceCommand = connection.CreateCommand())
        {
            sequenceCommand.Transaction = transaction;
            sequenceCommand.CommandText = "SELECT nextval('audit.audit_entry_id_seq')";
            id = Convert.ToInt64(await sequenceCommand.ExecuteScalarAsync(token), System.Globalization.CultureInfo.InvariantCulture);
        }
        string previous;
        await using (var headCommand = connection.CreateCommand())
        {
            headCommand.Transaction = transaction;
            headCommand.CommandText = "SELECT last_hash FROM audit.audit_chain_head WHERE id = 1 FOR UPDATE";
            previous = (string?)await headCommand.ExecuteScalarAsync(token) ?? new string('0', 64);
        }

        var now = DateTimeOffset.UtcNow;
        var occurredAt = new DateTimeOffset(now.Ticks - now.Ticks % 10, TimeSpan.Zero);
        var entry = ToEntry(record, previous, occurredAt, id);
        db.Entries.Add(entry);
        await db.SaveChangesAsync(token);

        await using var update = connection.CreateCommand();
        update.Transaction = transaction;
        update.CommandText = "UPDATE audit.audit_chain_head SET last_id = @id, last_hash = @hash WHERE id = 1";
        var idParameter = update.CreateParameter();
        idParameter.ParameterName = "id";
        idParameter.Value = entry.Id;
        update.Parameters.Add(idParameter);
        var hashParameter = update.CreateParameter();
        hashParameter.ParameterName = "hash";
        hashParameter.Value = entry.Hash;
        update.Parameters.Add(hashParameter);
        await update.ExecuteNonQueryAsync(token);
    }, ct);
    internal static AuditEntry ToEntry(AuditRecord r, string prev, DateTimeOffset at, long id)
    {
        var e = new AuditEntry { Id=id, OccurredAt=at, Kind=r.Kind, ActorId=r.ActorId, ActorNameSnapshot=r.ActorNameSnapshot,
            EntityType=r.EntityType, EntityId=r.EntityId, RootType=r.RootType, RootId=r.RootId, Action=r.Action, FromStatus=r.FromStatus,
            ToStatus=r.ToStatus, Note=r.Note, CorrelationId=r.CorrelationId, Before=Json(r.Before), After=Json(r.After),
            Payload=Json(r.SourceEventId is null ? r.Payload : new { sourceEventId = r.SourceEventId, data = r.Payload }), PrevHash=prev };
        e.OnBehalfOf = r.OnBehalfOf;
        e.Hash = HashChain.Compute(e); return e;
    }
    private static string? Json(object? value) => value is null ? null : CanonicalJson.Serialize(JsonSerializer.SerializeToElement(value, JsonConfig.Options));
}
public static class HashChain
{
    public static string Compute(AuditEntry e)
    {
        var canonical = string.Join('|', e.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            e.OccurredAt.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", System.Globalization.CultureInfo.InvariantCulture),
            e.Kind.ToString(), e.ActorId?.ToString("D") ?? "", e.ActorNameSnapshot, e.OnBehalfOf?.ToString("D") ?? "",
            e.EntityType, e.EntityId.ToString("D"), e.RootType, e.RootId.ToString("D"), e.Action, e.FromStatus ?? "", e.ToStatus ?? "",
            e.Note ?? "", e.CorrelationId ?? "", CanonicalJson.NormalizeStored(e.Before),
            CanonicalJson.NormalizeStored(e.After), CanonicalJson.NormalizeStored(e.Payload));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(e.PrevHash + canonical))).ToLowerInvariant();
    }
}

public static class CanonicalJson
{
    public static string NormalizeStored(string? json)
    {
        if (json is null) return "";
        using var document = JsonDocument.Parse(json);
        return Serialize(document.RootElement);
    }

    public static string Serialize(JsonElement element)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream)) Write(writer, element);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void Write(Utf8JsonWriter writer, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject().OrderBy(x => x.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    Write(writer, property.Value);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray()) Write(writer, item);
                writer.WriteEndArray();
                break;
            default:
                element.WriteTo(writer);
                break;
        }
    }
}

public sealed class AuditSaveChangesInterceptor(IAuditAppender appender, ICurrentUserProvider users) : SaveChangesInterceptor
{
    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
        InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (eventData.Context is not { } context) return result;
        foreach (var entry in context.ChangeTracker.Entries().Where(x => x.State is EntityState.Added or EntityState.Modified or EntityState.Deleted).ToArray())
        {
            var type = entry.Metadata.ClrType;
            var audited = type.GetCustomAttribute<AuditedAttribute>();
            if (audited is null) continue;
            var key = entry.Metadata.FindPrimaryKey()?.Properties.FirstOrDefault();
            if (key is null) continue;
            var keyValue = entry.State == EntityState.Deleted ? entry.Property(key.Name).OriginalValue : entry.Property(key.Name).CurrentValue;
            if (!TryGuid(keyValue, out var entityId)) continue;

            var ignored = type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
                .Where(x => x.GetCustomAttribute<AuditIgnoreAttribute>() is not null)
                .Select(x => x.Name).Append("Version").ToHashSet(StringComparer.OrdinalIgnoreCase);
            var changed = entry.Properties.Where(x => !ignored.Contains(x.Metadata.Name)
                    && (entry.State != EntityState.Modified || x.IsModified))
                .ToArray();
            if (entry.State == EntityState.Modified && changed.Length == 0) continue;
            var before = entry.State == EntityState.Added ? null : changed.ToDictionary(x => x.Metadata.Name, x => x.OriginalValue);
            var after = entry.State == EntityState.Deleted ? null : changed.ToDictionary(x => x.Metadata.Name, x => x.CurrentValue);

            var root = type.GetCustomAttribute<AuditRootAttribute>();
            var rootValue = root is null ? entityId : entry.Property(root.IdProperty).CurrentValue;
            if (!TryGuid(rootValue, out var rootId)) continue;
            var actor = users.Current();
            var action = entry.State switch
            {
                EntityState.Added => "ENTITY_INSERT",
                EntityState.Modified => "ENTITY_UPDATE",
                EntityState.Deleted => "ENTITY_DELETE",
                _ => "ENTITY_UPDATE",
            };
            await appender.AppendAsync(new(AuditKind.TECHNICAL, actor.IsSystem ? null : actor.Id,
                actor.FullName, audited.EntityType, entityId, root?.Type ?? audited.EntityType, rootId,
                action, Before: before, After: after, CorrelationId: PortFlow.Shared.Web.CorrelationId.Current), cancellationToken);
        }
        return result;
    }

    private static bool TryGuid(object? value, out Guid id)
    {
        if (value is Guid guid) { id = guid; return true; }
        if (Guid.TryParse(value?.ToString(), out id)) return true;
        id = default;
        return false;
    }
}
