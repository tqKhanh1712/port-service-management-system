using Dapper;
using Npgsql;

namespace PortFlow.Shared.Scheduling;

/// <summary>
/// Khóa job trên bảng <c>shared.shedlock</c> theo đúng giao thức ShedLock (JdbcTemplateLockProvider, usingDbTime),
/// nên dùng chung được bảng với bản Java.
/// </summary>
public sealed class JobLockProvider(NpgsqlDataSource dataSource)
{
    private static readonly string MachinePrefix =
        Environment.MachineName.Length > 200 ? Environment.MachineName[..200] : Environment.MachineName;

    public async Task<string?> TryAcquireAsync(string name, TimeSpan lockAtMostFor, CancellationToken ct)
    {
        var owner = $"{MachinePrefix}:{Guid.NewGuid():N}";
        return await TryLockWithOwnerAsync(name, lockAtMostFor, owner, ct) ? owner : null;
    }

    public Task<bool> TryLockAsync(string name, TimeSpan lockAtMostFor, CancellationToken ct) =>
        TryLockWithOwnerAsync(name, lockAtMostFor, MachinePrefix, ct);

    public Task UnlockAsync(string name, TimeSpan lockAtLeastFor, CancellationToken ct) =>
        UnlockAsync(name, lockAtLeastFor, MachinePrefix, ct);

    public async Task UnlockAsync(string name, TimeSpan lockAtLeastFor, string owner, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE shared.shedlock
            SET lock_until = CASE WHEN locked_at + make_interval(secs => @atLeast) > now()
                                  THEN locked_at + make_interval(secs => @atLeast) ELSE now() END
            WHERE name = @name AND locked_by = @by
            """, new { name, atLeast = lockAtLeastFor.TotalSeconds, by = owner }, cancellationToken: ct));
    }

    private async Task<bool> TryLockWithOwnerAsync(string name, TimeSpan lockAtMostFor, string owner, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        var args = new { name, atMost = lockAtMostFor.TotalSeconds, by = owner };
        var inserted = await connection.ExecuteAsync(new CommandDefinition("""
            INSERT INTO shared.shedlock (name, lock_until, locked_at, locked_by)
            VALUES (@name, now() + make_interval(secs => @atMost), now(), @by)
            ON CONFLICT (name) DO NOTHING
            """, args, cancellationToken: ct));
        if (inserted == 1)
        {
            return true;
        }
        return await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE shared.shedlock
            SET lock_until = now() + make_interval(secs => @atMost), locked_at = now(), locked_by = @by
            WHERE name = @name AND lock_until <= now()
            """, args, cancellationToken: ct)) == 1;
    }
}
