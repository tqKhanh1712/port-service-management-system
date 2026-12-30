using System.Text.Json;

using Dapper;

using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging;

using NodaTime;

using PortFlow.ESign.Api;
using PortFlow.ESign.Domain;
using PortFlow.ESign.Infrastructure;
using PortFlow.Shared.Events;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Scheduling;
using PortFlow.Shared.Security;
using PortFlow.Shared.Time;

namespace PortFlow.ESign.Application;

public sealed class SigningSender(SigningRepository repo, ITransactionRunner tx, IBusinessClock clock,
    IESignProvider provider, SigningFileStore files, IOptions<SigningOptions> options, DomainEventPublisher events,
    EventMetadataFactory metadata, SigningService service, SigningTelemetry telemetry, SigningHandlers handlers) : IScheduledJob
{
    public string Name => "esign.sender";
    public JobSchedule Schedule => JobSchedule.WithFixedDelay(TimeSpan.FromSeconds(2));
    public TimeSpan LockAtMostFor => TimeSpan.FromMinutes(2);
    public async Task RunAsync(CancellationToken ct)
    {
        var o = options.Value;
        var row = await tx.ExecuteAsync(async token =>
        {
            var now = clock.Now();
            var row = (await repo.QueryAsync("WHERE (status='PENDING_SEND' AND next_attempt_at<=@now) OR (status='SENDING' AND updated_at<@lease) ORDER BY next_attempt_at LIMIT 1 FOR UPDATE SKIP LOCKED",
                new { now, lease = now - Duration.FromTimeSpan(o.SendLease) }, token)).FirstOrDefault();
            if (row is null) return null;
            var document = await handlers.Get(row.DocumentType).LoadForSigningAsync(row.DocumentId, token);
            if (document.Status == "CANCELLED")
            {
                var previous = row.Status; row.Status = "CANCELLED"; row.LastError = "SIG_DOCUMENT_CANCELLED";
                await service.FinishAsync(row, previous, "SENDER", SystemUser.Instance, token); return null;
            }
            if (row.ExpiresAt <= now) { var previous = row.Status; row.Status = "EXPIRED"; row.LastError = "SESSION_EXPIRED"; await service.FinishAsync(row, previous, "SENDER", SystemUser.Instance, token); return null; }
            var from = row.Status; row.Status = "SENDING"; row.Attempt++;
            await repo.SaveAsync(row, now, token); await repo.LogAsync(row, from, "SENDER", true, now, token); return row;
        }, ct);
        if (row is null) return;
        telemetry.SendAttempts.Add(1);
        string? envelope = null; string? error = null;
        try
        {
            var pdf = await files.ReadAsync(row.FileId, ct);
            if (SigningFileStore.Hash(pdf) != row.FileSha256) throw SigningRules.Error("SIG_FILE_HASH_MISMATCH");
            envelope = await provider.SendAsync(row, await repo.SignersAsync(row.Id, ct), pdf, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { telemetry.SendFailures.Add(1); error = ex is PortFlow.Shared.Domain.DomainException d ? d.Code.Code : "SIG_PROVIDER_UNAVAILABLE"; }
        await tx.ExecuteAsync(async token =>
        {
            var latest = (await repo.GetAsync(row.Id, token, true))!;
            // A recovered worker must not overwrite a newer claim.
            if (latest.Status != "SENDING" || latest.Attempt != row.Attempt) return;
            if (envelope is not null) { latest.EnvelopeId = envelope; latest.Status = "IN_PROGRESS"; latest.LastError = null; latest.LastProviderUpdateAt = clock.Now(); }
            else
            {
                latest.LastError = error; latest.Status = latest.Attempt >= o.MaxAttempts || error == "SIG_FILE_HASH_MISMATCH" ? "PENDING_MANUAL_RETRY" : "PENDING_SEND";
                latest.NextAttemptAt = clock.Now() + Duration.FromTimeSpan(SigningRules.Backoff(latest.Attempt, o.BaseDelay, o.MaxDelay));
            }
            await repo.SaveAsync(latest, clock.Now(), token); await repo.LogAsync(latest, "SENDING", "SENDER", true, clock.Now(), token);
            if (latest.Status == "PENDING_MANUAL_RETRY") await events.PublishAsync(new SigningNeedsManualRetry(metadata.Create(SystemUser.Instance), latest.Id, latest.DocumentType, latest.DocumentId, latest.LastError!), token);
        }, ct);
    }
}

public sealed class SigningWebhookWorker(DbSession db, SigningRepository repo, ITransactionRunner tx, SigningService service,
    IBusinessClock clock, SigningTelemetry telemetry) : IScheduledJob
{
    public string Name => "esign.webhook";
    public JobSchedule Schedule => JobSchedule.WithFixedDelay(TimeSpan.FromSeconds(2));
    public async Task RunAsync(CancellationToken ct)
    {
        Inbox? claimed = null;
        try
        {
            await tx.ExecuteAsync(async token =>
            {
                var connection = await db.OpenAsync(token);
                var inbox = await connection.QueryFirstOrDefaultAsync<Inbox>(new CommandDefinition("""
            SELECT provider,provider_event_id AS EventId,payload::text AS Payload,received_at AS ReceivedAt
            FROM esign.webhook_inbox WHERE processed_at IS NULL AND next_attempt_at<=now() ORDER BY next_attempt_at LIMIT 1 FOR UPDATE SKIP LOCKED
            """, transaction: db.Transaction, cancellationToken: token));
                if (inbox is null) return;
                claimed = inbox;
                var update = JsonSerializer.Deserialize<ProviderEvent>(inbox.Payload, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
                var row = await repo.EnvelopeAsync(inbox.Provider, update.EnvelopeId, token);
                if (row is null && clock.Now() - inbox.ReceivedAt < Duration.FromMinutes(10))
                {
                    await repo.ExecuteAsync("UPDATE esign.webhook_inbox SET next_attempt_at=now()+interval '10 seconds' WHERE provider=@Provider AND provider_event_id=@EventId", inbox, token);
                    return; // callback can beat send response; do not starve unrelated envelopes
                }
                var result = "UNKNOWN_ENVELOPE";
                if (row is not null) { var before = row.Status; await service.ApplyAsync(row, update, "WEBHOOK", token); result = before == row.Status ? "IGNORED_STALE" : "APPLIED"; }
                await repo.ExecuteAsync("UPDATE esign.webhook_inbox SET result=@result,processed_at=@now WHERE provider=@Provider AND provider_event_id=@EventId",
                    new { result, now = clock.Now(), inbox.Provider, inbox.EventId }, token);
            }, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) when (claimed is not null)
        {
            telemetry.WebhookRetries.Add(1);
            // The failed document transaction has rolled back. Persist retry scheduling separately.
            await tx.ExecuteAsync(token => repo.ExecuteAsync("""
            UPDATE esign.webhook_inbox SET attempts=attempts+1,last_error='SIG_WEBHOOK_PROCESSING_FAILED',
                next_attempt_at=now()+least(3600,10*power(2,least(attempts,9)))*interval '1 second'
            WHERE provider=@Provider AND provider_event_id=@EventId AND processed_at IS NULL
            """, claimed, token), ct);
        }
    }
    private sealed record Inbox(string Provider, string EventId, string Payload, Instant ReceivedAt);
}

public sealed class SigningReconciler(SigningRepository repo, ITransactionRunner tx, SigningService service,
    IESignProvider provider, IBusinessClock clock, IOptions<SigningOptions> options, ILogger<SigningReconciler> log) : IScheduledJob
{
    public string Name => "esign.reconcile";
    public JobSchedule Schedule => JobSchedule.ByCron("0 */15 * * * *");
    public async Task RunAsync(CancellationToken ct)
    {
        var now = clock.Now();
        var rows = await repo.QueryAsync("WHERE status=ANY(@active) AND (expires_at<=@now OR (status='IN_PROGRESS' AND last_provider_update_at<=@stale)) ORDER BY expires_at LIMIT 50",
            new { active = SigningRules.Active, now, stale = now - Duration.FromTimeSpan(options.Value.StaleAfter) }, ct);
        foreach (var candidate in rows)
        {
            try
            {
                ProviderEvent? update = null;
                if (candidate.EnvelopeId is not null) { try { update = await provider.StatusAsync(candidate.EnvelopeId, ct); } catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; } catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { } }
                await tx.ExecuteAsync(async token =>
                {
                    var row = (await repo.GetAsync(candidate.Id, token, true))!; if (SigningRules.IsTerminal(row.Status)) return;
                    if (update is not null && row.Status == "IN_PROGRESS") await service.ApplyAsync(row, update, "RECONCILER", token);
                    if (!SigningRules.IsTerminal(row.Status) && row.ExpiresAt <= clock.Now())
                    {
                        var from = row.Status; row.Status = "EXPIRED"; row.LastError = "SESSION_EXPIRED"; await service.FinishAsync(row, from, "RECONCILER", SystemUser.Instance, token);
                    }
                    else if (!SigningRules.IsTerminal(row.Status) && update is not null) { row.LastProviderUpdateAt = clock.Now(); await repo.SaveAsync(row, clock.Now(), token); }
                }, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { log.LogWarning("Reconciliation deferred for session {Id}: {ErrorType}", candidate.Id, ex.GetType().Name); }
        }
    }
}
