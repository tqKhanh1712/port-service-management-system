using System.Text.Json;
using Dapper;
using NodaTime;
using PortFlow.Customer.Api;
using PortFlow.Shared.Config;
using PortFlow.Shared.Events;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Web;

namespace PortFlow.Customer.Infrastructure;

public sealed record CustomerHistoryItem(Guid Id, string Action, Instant OccurredAt, Guid ActorId, string ActorName,
    string CorrelationId, string? Reason, JsonElement? Before, JsonElement After, IReadOnlyList<string> ChangedFields);

/// <summary>Customer-owned immutable journal. Written atomically; F10 may additionally consume the outbox events.</summary>
public sealed class CustomerHistory(DbSession session, ITransactionRunner transactions)
{
    public async Task AppendAsync(EventMetadata meta, string action, CustomerSnapshot? before, CustomerSnapshot after,
        string? reason, IReadOnlyList<string> changedFields, CancellationToken ct)
    {
        transactions.RequireTransaction();
        var connection = await session.OpenAsync(ct);
        await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO customer.history
                (id, customer_id, action, occurred_at, actor_id, actor_name, correlation_id, reason, before_snapshot, after_snapshot, changed_fields)
            VALUES (@EventId, @Id, @action, @OccurredAt, @ActorId, @ActorName, @CorrelationId, @reason,
                    CAST(@beforeJson AS jsonb), CAST(@afterJson AS jsonb), @fields)
            """, new
        {
            meta.EventId, after.Id, action, meta.OccurredAt, meta.ActorId, meta.ActorName, meta.CorrelationId, reason,
            beforeJson = before is null ? null : JsonSerializer.Serialize(before, JsonConfig.Options),
            afterJson = JsonSerializer.Serialize(after, JsonConfig.Options), fields = changedFields.ToArray(),
        }, session.Transaction, cancellationToken: ct));
    }

    public async Task<PageResponse<CustomerHistoryItem>> ListAsync(Guid id, int page, int size, CancellationToken ct)
    {
        new CustomerSearch(Page: page, Size: size).Validate();
        var connection = await session.OpenAsync(ct);
        using var results = await connection.QueryMultipleAsync(new CommandDefinition("""
            SELECT count(*) FROM customer.history WHERE customer_id = @id;
            SELECT id, action, occurred_at AS OccurredAt, actor_id AS ActorId, actor_name AS ActorName,
                correlation_id AS CorrelationId, reason, before_snapshot AS BeforeSnapshot,
                after_snapshot AS AfterSnapshot, changed_fields AS ChangedFields
            FROM customer.history WHERE customer_id = @id ORDER BY occurred_at DESC, id DESC LIMIT @size OFFSET @offset;
            """, new { id, size, offset = (long)page * size }, session.Transaction, cancellationToken: ct));
        var total = await results.ReadSingleAsync<long>();
        var rows = await results.ReadAsync<HistoryRow>();
        return new(rows.Select(r => new CustomerHistoryItem(r.Id, r.Action, r.OccurredAt, r.ActorId, r.ActorName,
            r.CorrelationId, r.Reason, r.BeforeSnapshot is null ? null : Parse(r.BeforeSnapshot), Parse(r.AfterSnapshot),
            r.ChangedFields)).ToList(), total, page, size);
    }

    private static JsonElement Parse(string value) => JsonSerializer.Deserialize<JsonElement>(value);
    private sealed class HistoryRow
    {
        public Guid Id { get; set; }
        public string Action { get; set; } = "";
        public Instant OccurredAt { get; set; }
        public Guid ActorId { get; set; }
        public string ActorName { get; set; } = "";
        public string CorrelationId { get; set; } = "";
        public string? Reason { get; set; }
        public string? BeforeSnapshot { get; set; }
        public string AfterSnapshot { get; set; } = "{}";
        public string[] ChangedFields { get; set; } = [];
    }
}
