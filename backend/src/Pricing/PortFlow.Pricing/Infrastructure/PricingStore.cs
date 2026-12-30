using Dapper;

using PortFlow.Shared.Persistence;

namespace PortFlow.Pricing.Infrastructure;

/// <summary>
/// Lightweight Dapper data-access helper sharing the scoped <see cref="DbSession"/> connection and transaction.
/// </summary>
public sealed class PricingStore(DbSession session)
{
    public async Task<List<T>> QueryAsync<T>(string sql, object? args = null, CancellationToken ct = default)
    {
        var conn = await session.OpenAsync(ct);
        var rows = await conn.QueryAsync<T>(
            new CommandDefinition(sql, args, session.Transaction, cancellationToken: ct));
        return rows.ToList();
    }

    public async Task<T?> QuerySingleOrDefaultAsync<T>(string sql, object? args = null, CancellationToken ct = default)
    {
        var conn = await session.OpenAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<T>(
            new CommandDefinition(sql, args, session.Transaction, cancellationToken: ct));
    }

    public async Task<int> ExecuteAsync(string sql, object? args = null, CancellationToken ct = default)
    {
        var conn = await session.OpenAsync(ct);
        return await conn.ExecuteAsync(
            new CommandDefinition(sql, args, session.Transaction, cancellationToken: ct));
    }

    public Task<int> LockChainAsync(string scope, Guid? scopeId, string serviceType, CancellationToken ct = default) =>
        ExecuteAsync(
            "SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))",
            new { key = $"pricing:{scope}:{scopeId}:{serviceType}" },
            ct);

    public Task<List<Guid>> LockRowsAsync(IEnumerable<Guid> ids, CancellationToken ct = default) =>
        QueryAsync<Guid>(
            "SELECT id FROM pricing.price_list WHERE id = ANY(@ids) ORDER BY id FOR UPDATE",
            new { ids = ids.Distinct().Order().ToArray() },
            ct);

    public async Task<string> SnapshotAsync(Guid id, CancellationToken ct = default) =>
        (await QueryAsync<string>(@"
            SELECT (to_jsonb(p) || jsonb_build_object('lines',
              (SELECT coalesce(jsonb_agg(to_jsonb(l) ORDER BY l.service_code), '[]'::jsonb)
               FROM pricing.price_list_line l WHERE l.price_list_id = p.id)))::text
            FROM pricing.price_list p WHERE p.id = @id",
            new { id },
            ct)).Single();

    public Task<int> RecordAuditAsync(
        Guid id,
        Guid actor,
        string action,
        CancellationToken ct = default,
        string? comment = null,
        string? beforeSnapshot = null) =>
        ExecuteAsync(@"
            INSERT INTO pricing.price_list_history(
                id, price_list_id, actor_id, actor_name, action, comment, before_snapshot, snapshot)
            SELECT @historyId,
                   p.id,
                   @actor,
                   coalesce((SELECT full_name FROM identity.app_user WHERE id = @actor), 'System'),
                   @action,
                   @comment,
                   @beforeSnapshot::jsonb,
                   to_jsonb(p) || jsonb_build_object('lines',
                     (SELECT coalesce(jsonb_agg(to_jsonb(l) ORDER BY l.service_code), '[]'::jsonb)
                      FROM pricing.price_list_line l WHERE l.price_list_id = p.id))
            FROM pricing.price_list p
            WHERE p.id = @id",
            new { historyId = Guid.CreateVersion7(), id, actor, action, comment, beforeSnapshot },
            ct);
}
