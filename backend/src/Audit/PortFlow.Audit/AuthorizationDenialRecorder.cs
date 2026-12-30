using PortFlow.Shared.Audit;
using System.Collections.Concurrent;
using PortFlow.Identity.Api;
using PortFlow.Shared.Persistence;

namespace PortFlow.Audit;

public sealed class AuthorizationDenialRecorder(IAuditAppender appender, ITransactionRunner tx) : IAuthorizationDenialRecorder
{
    private static readonly ConcurrentDictionary<string, DateTimeOffset> Recent = new(StringComparer.Ordinal);

    public async Task RecordDeniedAsync(Guid? actorId, string actorName, string method, string path,
        string? correlationId, IReadOnlyList<string> failedPermissions, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var key = $"{actorId?.ToString("N") ?? "anonymous"}|{method}|{path}";
        if (Recent.TryGetValue(key, out var previous) && now - previous < TimeSpan.FromMinutes(1)) return;
        Recent[key] = now;
        if (Recent.Count > 10_000)
        {
            foreach (var item in Recent.Where(x => now - x.Value > TimeSpan.FromMinutes(2)).Take(2_000))
                Recent.TryRemove(item.Key, out _);
        }

        var subjectId = actorId ?? Guid.NewGuid();
        await tx.ExecuteAsync(async token =>
        {
            await appender.AppendAsync(new(AuditKind.SECURITY, actorId, actorName, "HTTP_REQUEST", subjectId,
                "USER", subjectId, "ATTEMPT_DENIED", Note: $"{method} {path}", CorrelationId: correlationId,
                Payload: new { failedPermissions }), token);
        }, ct);
    }
}
