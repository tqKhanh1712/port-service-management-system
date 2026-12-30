using System.Net;
using System.Net.Mail;

using Microsoft.Extensions.Options;

using NodaTime;

using PortFlow.ESign.Api;
using PortFlow.ESign.Domain;
using PortFlow.ESign.Infrastructure;
using PortFlow.Shared.Audit;
using PortFlow.Shared.Events;
using PortFlow.Shared.Id;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Security;
using PortFlow.Shared.Time;

namespace PortFlow.ESign.Application;

public sealed class SigningService(SigningRepository repo, SigningHandlers handlers, SigningFileStore files,
    ITransactionRunner tx, IBusinessClock clock, IOptions<SigningOptions> options, DomainEventPublisher events,
    EventMetadataFactory metadata, IESignProvider provider, SigningTelemetry telemetry, IAuditAppender audit) : ISigningService
{
    public async Task<SigningSessionView?> LatestAsync(string documentType, Guid documentId, ICurrentUser actor, CancellationToken ct = default)
    {
        if (!actor.IsSystem) await handlers.Get(documentType).CheckReadAsync(documentId, actor, ct);
        var row = (await repo.QueryAsync("WHERE document_type=@documentType AND document_id=@documentId ORDER BY created_at DESC,id DESC LIMIT 1", new { documentType, documentId }, ct)).FirstOrDefault();
        return row is null ? null : await repo.ViewAsync(row, ct);
    }
    public Task<Guid> RequestAsync(string type, Guid documentId, ICurrentUser actor, CancellationToken ct = default) => tx.ExecuteAsync(async token =>
    {
        var handler = handlers.Get(type);
        if (!actor.IsSystem) await handler.CheckSendAsync(documentId, actor, token);
        var doc = await handler.LoadForSigningAsync(documentId, token); // Document row lock serializes request and approval.
        if (!doc.RequiresESign) throw SigningRules.Error("SIG_ESIGN_NOT_REQUIRED");
        if ((await repo.QueryAsync("WHERE document_type=@type AND document_id=@documentId AND status='SIGNED' LIMIT 1", new { type, documentId }, token)).Count > 0)
            throw SigningRules.Error("SIG_DOCUMENT_ALREADY_SIGNED");
        if ((await repo.QueryAsync("WHERE document_type=@type AND document_id=@documentId AND status=ANY(@active)",
            new { type, documentId, active = SigningRules.Active }, token)).Count > 0) throw SigningRules.Error("SIG_SESSION_ACTIVE");
        if (doc.Status != "APPROVED") throw SigningRules.Error("SIG_DOCUMENT_NOT_APPROVED");
        if (doc.Signers.Count is 0 or > 100 || doc.Signers.Select(s => s.Order).Distinct().Count() != doc.Signers.Count
            || doc.Signers.Any(s => s.Order < 1 || s.UserId == Guid.Empty || string.IsNullOrWhiteSpace(s.Name) || !MailAddress.TryCreate(s.Email, out var mail) || mail.Address != s.Email))
            throw SigningRules.Error("SIG_SIGNERS_INVALID", HttpStatusCode.UnprocessableEntity);
        var id = UuidV7.Next(); var now = clock.Now();
        var rendered = await handlers.Renderer(type).RenderAsync(documentId, token);
        var fileId = await files.PutAsync(id, rendered.Content, rendered.FileName, actor.Id, token);
        var hash = SigningFileStore.Hash(rendered.Content);
        await repo.ExecuteAsync("""
            INSERT INTO esign.signing_session(id,document_type,document_id,provider,file_id,file_sha256,expires_at,created_by,created_at,updated_at,next_attempt_at)
            VALUES(@id,@type,@documentId,@provider,@fileId,@hash,@expires,@actor,@now,@now,@now)
            """, new { id, type, documentId, provider = options.Value.Provider, fileId, hash, expires = now + Duration.FromTimeSpan(options.Value.SessionTtl), actor = actor.Id, now }, token);
        var orderedSigners = doc.Signers.OrderBy(s => s.Order).ToList();
        if (!actor.IsSystem && orderedSigners.Any(s => s.UserId == actor.Id))
        {
            orderedSigners = orderedSigners
                .OrderBy(s => s.UserId == actor.Id ? 0 : 1)
                .ThenBy(s => s.Order)
                .Select((s, i) => s with { Order = i + 1 })
                .ToList();
        }
        foreach (var signer in orderedSigners) await repo.ExecuteAsync("""
            INSERT INTO esign.signing_signer(session_id,signer_order,user_id,name,email)VALUES(@id,@Order,@UserId,@Name,@Email)
            """, new { id, signer.Order, signer.UserId, signer.Name, signer.Email }, token);
        var row = (await repo.GetAsync(id, token))!;
        await repo.LogAsync(row, null, "SYSTEM", true, now, token);
        await handler.OnSigningStartedAsync(documentId, id, token);
        await events.PublishAsync(new SigningStarted(metadata.Create(actor), id, type, documentId), token);
        return id;
    }, ct);

    public async Task<SigningRow> ReadAsync(Guid id, ICurrentUser actor, CancellationToken ct, bool adminQueue = false)
    {
        var row = await repo.GetAsync(id, ct) ?? throw SigningRules.Error("SIG_NOT_FOUND", HttpStatusCode.NotFound);
        if (!adminQueue) await handlers.Get(row.DocumentType).CheckReadAsync(row.DocumentId, actor, ct);
        return row;
    }
    public Task CancelAsync(Guid id, string? reason, ICurrentUser actor, CancellationToken ct) => tx.ExecuteAsync(async token =>
    {
        var validReason = SigningRules.Reason(reason);
        var row = await repo.GetAsync(id, token, true) ?? throw SigningRules.Error("SIG_NOT_FOUND", HttpStatusCode.NotFound);
        await handlers.Get(row.DocumentType).CheckReadAsync(row.DocumentId, actor, token);
        SigningRules.RequireCancel(row.Status);
        if (row.EnvelopeId is not null) await provider.CancelAsync(row.EnvelopeId, token);
        var from = row.Status; row.Status = "CANCELLED"; row.LastError = validReason;
        await repo.ExecuteAsync("UPDATE esign.signing_session SET cancelled_by=@actor WHERE id=@id", new { id, actor = actor.Id }, token);
        await FinishAsync(row, from, "USER", actor, token);
        await audit.AppendAsync(new(AuditKind.BUSINESS, actor.Id, actor.FullName, "SIGNING_SESSION", row.Id,
            row.DocumentType, row.DocumentId, "SIGNING_CANCELLED", FromStatus: from, ToStatus: row.Status, Note: validReason,
            Payload: new { row.Provider, row.Attempt, row.DocumentType, row.DocumentId }), token);
    }, ct);
    public Task RetryAsync(Guid id, ICurrentUser actor, CancellationToken ct) => tx.ExecuteAsync(async token =>
    {
        var row = await repo.GetAsync(id, token, true) ?? throw SigningRules.Error("SIG_NOT_FOUND", HttpStatusCode.NotFound);
        SigningRules.RequireRetry(row.Status);
        if (row.ExpiresAt <= clock.Now()) throw SigningRules.Error("SIG_SESSION_EXPIRED");
        var from = row.Status; row.Status = "PENDING_SEND"; row.Attempt = 0; row.NextAttemptAt = clock.Now(); row.LastError = null;
        await repo.SaveAsync(row, clock.Now(), token); await repo.LogAsync(row, from, "USER", true, clock.Now(), token);
        await repo.ExecuteAsync("UPDATE esign.signing_event_log SET payload=CAST(@payload AS jsonb) WHERE id=(SELECT max(id) FROM esign.signing_event_log WHERE session_id=@id)",
            new { id, payload = System.Text.Json.JsonSerializer.Serialize(new { actorId = actor.Id, action = "MANUAL_RETRY" }) }, token);
        await audit.AppendAsync(new(AuditKind.BUSINESS, actor.Id, actor.FullName, "SIGNING_SESSION", row.Id,
            row.DocumentType, row.DocumentId, "SIGNING_MANUAL_RETRY", FromStatus: from, ToStatus: row.Status,
            Payload: new { row.Attempt, row.NextAttemptAt }), token);
    }, ct);
    public async Task FinishAsync(SigningRow row, string from, string source, ICurrentUser actor, CancellationToken ct, string? eventId = null)
    {
        telemetry.Transitions.Add(1, new KeyValuePair<string, object?>("status", row.Status));
        await repo.SaveAsync(row, clock.Now(), ct); await repo.LogAsync(row, from, source, true, clock.Now(), ct, eventId);
        var handler = handlers.Get(row.DocumentType);
        if (row.Status == "SIGNED")
        {
            await handler.OnSignedAsync(row.DocumentId, row.Id, row.SignedFileId!.Value, row.SignedFileSha256!, ct);
            await events.PublishAsync(new SigningCompleted(metadata.Create(actor), row.Id, row.DocumentType, row.DocumentId, row.SignedFileId.Value, row.SignedFileSha256!), ct);
        }
        else
        {
            await handler.OnSigningFailedAsync(row.DocumentId, row.Id, row.LastError ?? row.Status, ct);
            await events.PublishAsync(new SigningFailed(metadata.Create(actor), row.Id, row.DocumentType, row.DocumentId, row.LastError ?? row.Status), ct);
        }
    }
    public async Task ApplyAsync(SigningRow row, ProviderEvent update, string source, CancellationToken ct)
    {
        if (row.EnvelopeId != update.EnvelopeId) throw SigningRules.Error("SIG_ENVELOPE_MISMATCH");
        var next = SigningRules.ProviderStatus(update.Status); var from = row.Status;
        if (!SigningRules.CanApply(from, next))
        {
            await repo.LogAsync(row, from, source, false, clock.Now(), ct, update.EventId); return;
        }
        var document=await handlers.Get(row.DocumentType).LoadForSigningAsync(row.DocumentId,ct);
        if(document.Status=="CANCELLED"){
            row.Status="CANCELLED";row.LastError="SIG_DOCUMENT_CANCELLED";
            await FinishAsync(row,from,source,SystemUser.Instance,ct,update.EventId);
            return;
        }
        if (next == "SIGNED")
        {
            if (update.SignedDocument is null) throw SigningRules.Error("SIG_PROVIDER_RESPONSE_INVALID");
            var pdf = await provider.DownloadAsync(update.SignedDocument, ct); var hash = SigningFileStore.Hash(pdf);
            if (!string.Equals(hash, update.SignedDocument.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                next = "FAILED"; row.LastError = "SIG_SIGNED_HASH_MISMATCH";
            }
            else
            {
                row.SignedFileId = await files.PutAsync(row.Id, pdf, "signed.pdf", SystemUser.SystemId, ct); row.SignedFileSha256 = hash;
            }
        }
        else row.LastError = (update.Reason ?? next)[..Math.Min(2000, (update.Reason ?? next).Length)];
        row.Status = next; row.LastProviderUpdateAt = clock.Now();
        await FinishAsync(row, from, source, SystemUser.Instance, ct, update.EventId);
    }
}
