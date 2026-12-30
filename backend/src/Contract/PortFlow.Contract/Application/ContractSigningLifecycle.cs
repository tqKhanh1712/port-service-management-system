using Microsoft.EntityFrameworkCore;

using NodaTime;

using PortFlow.Contract.Api.Events;
using PortFlow.Contract.Domain;
using PortFlow.Contract.Infrastructure;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Events;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Time;
namespace PortFlow.Contract.Application;

// F04 evidence checks; the F08 bridge supplies persisted session evidence through its public API.
internal enum SigningPhase { PendingSend, InProgress, PendingManualRetry, Signed, Failed, Cancelled, Expired }
internal sealed record SigningEvidence(Guid SessionId, SigningPhase Phase, string OriginalHash,
    string? SignedHash = null, Guid? SignedFileId = null, Instant? SignedAt = null);
internal interface IContractSigningSessions
{
    Task<SigningEvidence?> LatestAsync(Guid contractId, CancellationToken ct);
}
internal sealed class ContractSigningLifecycle(ContractDbContext db, ContractAccess access, ContractDocumentService documents,
    ContractTimeline timeline, ITransactionRunner tx, IBusinessClock clock, DomainEventPublisher events,
    EventMetadataFactory metadata, IEnumerable<IContractSigningSessions> sessions)
{
    private async Task<SigningEvidence> Latest(Guid id, CancellationToken ct)
    {
        var providers = sessions.ToList();
        if (providers.Count != 1) throw Invalid("F08 signing session query adapter is required");
        return await providers[0].LatestAsync(id, ct) ?? throw Invalid("Signing session is missing");
    }
    internal Task StartedAsync(Guid id, Guid sessionId, CancellationToken ct = default) => tx.ExecuteAsync(async t =>
    {
        var c = await access.ContractForUpdateAsync(null, id, t);
        if (c.Status != ContractStatus.APPROVED || !c.RequiresESign || c.SigningState == SigningState.SIGNED || clock.Today() > c.EffectiveTo)
            throw Invalid("Contract is not signable");
        var latest = await Latest(id, t);
        if (latest.SessionId != sessionId || latest.Phase is not (SigningPhase.PendingSend or SigningPhase.InProgress or SigningPhase.PendingManualRetry)) throw Invalid("Session is not the active signing session");
        var original = await documents.FinalContractAsync(id, t);
        if (!HashEquals(original.Sha256, latest.OriginalHash)) throw Invalid("Session original hash differs from the approved original");
        var artifact = await db.ApprovedDocuments.SingleAsync(a => a.DocumentType == "CONTRACT" && a.DocumentId == id && a.Revision == c.Revision, t);
        var binding = await db.SigningBindings.FindAsync([sessionId], t);
        if (binding is not null && binding.ApprovedDocumentId != artifact.Id) throw Invalid("Session is bound to a different approved revision");
        if (binding is null) db.SigningBindings.Add(new(sessionId, artifact.Id, clock.Now()));
        c.BeginSigning(clock.Now());
        await db.SaveChangesAsync(t);
    }, ct);
    // Retained for existing internal callers; the public F08 callback always carries the session ID.
    internal Task SignedAsync(Guid id, string signedHash, Guid signedFileId, CancellationToken ct = default) => CompleteAsync(id, null, signedHash, signedFileId, ct);
    internal Task SignedAsync(Guid id, Guid sessionId, string signedHash, Guid signedFileId, CancellationToken ct = default) => CompleteAsync(id, sessionId, signedHash, signedFileId, ct);
    private Task CompleteAsync(Guid id, Guid? sessionId, string signedHash, Guid signedFileId, CancellationToken ct) => tx.ExecuteAsync(async t =>
    {
        var c = await access.ContractForUpdateAsync(null, id, t);
        var latest = await Latest(id, t);
        if (sessionId is not null && latest.SessionId != sessionId) return; // A callback from an older attempt cannot overwrite a retry.
        if (latest.Phase != SigningPhase.Signed || latest.SignedFileId != signedFileId || !HashEquals(latest.SignedHash, signedHash)) throw Invalid("Callback is not the current signed session result");
        if (c.Status is ContractStatus.CANCELLED or ContractStatus.EXPIRED) return; // F08 keeps the signing evidence, never resurrect F04.
        if (c.Status is not (ContractStatus.APPROVED or ContractStatus.ACTIVE)) throw Invalid("Contract cannot accept a signing result");
        await CheckBinding(c.Id, c.Revision, latest, t);
        if (c.SigningState == SigningState.SIGNED) return;
        if (latest.SignedAt is not { } signedAt || signedAt > clock.Now() || c.ApprovedAt is null || signedAt < c.ApprovedAt) throw Invalid("Signing completion timestamp is invalid");
        c.MarkSigned(signedAt);
        if (c.CanActivate(clock.Today()))
        {
            c.Activate(clock.Today(), clock.Now());
            await timeline.ActivateAsync(c, clock.Now(), t);
            await events.PublishAsync(new ContractActivated(metadata.Create(), id, c.Number, c.CustomerId, c.EffectiveFrom, "ON_SIGNED"), t);
        }
        await db.SaveChangesAsync(t);
    }, ct);
    internal Task FailedAsync(Guid id, Guid sessionId, CancellationToken ct = default) => tx.ExecuteAsync(async t =>
    {
        var c = await access.ContractForUpdateAsync(null, id, t); var latest = await Latest(id, t);
        if (latest.SessionId != sessionId || c.Status != ContractStatus.APPROVED || c.SigningState == SigningState.SIGNED) return;
        if (latest.Phase is not (SigningPhase.Failed or SigningPhase.Cancelled or SigningPhase.Expired)) throw Invalid("Signing session is not terminally failed");
        await CheckBinding(id, c.Revision, latest, t); c.FailSigning(clock.Now()); await db.SaveChangesAsync(t);
    }, ct);
    private async Task CheckBinding(Guid id, int revision, SigningEvidence session, CancellationToken ct)
    {
        var artifact = await db.ApprovedDocuments.AsNoTracking().SingleOrDefaultAsync(a => a.DocumentType == "CONTRACT" && a.DocumentId == id && a.Revision == revision, ct) ?? throw Invalid("Approved revision artifact is missing");
        artifact.Read();
        if (!HashEquals(artifact.Sha256, session.OriginalHash) || !await db.SigningBindings.AnyAsync(b => b.SessionId == session.SessionId && b.ApprovedDocumentId == artifact.Id, ct)) throw Invalid("Session/revision/original binding is invalid");
    }
    private static bool HashEquals(string? a, string? b) => a is { Length: 64 } && b is { Length: 64 } && a.All(Uri.IsHexDigit) && b.All(Uri.IsHexDigit) && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    private static DomainException Invalid(string message) => new(ContractErrorCode.CTR_INVALID_STATE, message);
}
