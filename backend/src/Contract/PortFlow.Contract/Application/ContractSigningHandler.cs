using System.Net.Mail;
using Microsoft.Extensions.DependencyInjection;
using PortFlow.Contract.Domain;
using PortFlow.Contract.Infrastructure;
using PortFlow.ESign.Api;
using PortFlow.Identity.Api;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Security;
using PortFlow.Shared.Time;

namespace PortFlow.Contract.Application;

internal sealed class ContractSignerResolver(IUserDirectory users)
{
    internal async Task<IReadOnlyList<SignerSpec>> ResolveAsync(CancellationToken ct)
    {
        var directors = (await users.FindActiveByRoleAsync("DIRECTOR", ct))
            .GroupBy(u => u.Id).Select(g => g.First()).OrderBy(u => u.Id).ToList();
        if (directors.Count == 0 || directors.Any(u => u.Id == Guid.Empty || string.IsNullOrWhiteSpace(u.FullName)
            || !MailAddress.TryCreate(u.Email, out var email) || email.Address != u.Email))
            throw new DomainException(ContractErrorCode.CTR_INVALID_STATE, "Active DIRECTOR signers with valid names and email addresses are required");
        return directors.Select((u, index) => new SignerSpec(u.Id, u.FullName, u.Email!, index + 1)).ToList();
    }
}

internal sealed class ContractSigningHandler(ContractAccess access, ContractSigningLifecycle lifecycle,
    ContractSignerResolver signers) : ISignableDocumentHandler
{
    public string DocumentType => "CONTRACT";

    public async Task<SignableDocument> LoadForSigningAsync(Guid id, CancellationToken ct)
    {
        // Request and callbacks share F08's transaction. Terminal documents remain readable for late callbacks.
        var c = await access.ContractForUpdateAsync(null, id, ct);
        // F08 snapshots signers when it creates the session. A callback must not depend on
        // directors still being active after the session has already started.
        var people = c.Status == ContractStatus.APPROVED && c.RequiresESign && c.SigningState != SigningState.IN_PROGRESS
            ? await signers.ResolveAsync(ct) : [];
        return new(DocumentType, c.Id, c.Status.ToString(), c.RequiresESign, c.OwnerDepartmentId, people);
    }

    public async Task CheckReadAsync(Guid id, ICurrentUser actor, CancellationToken ct)
    {
        Require(actor, Permission.CONTRACT_READ);
        await access.ContractAsync(actor.IsSystem ? null : actor, id, ct);
    }

    public async Task CheckSendAsync(Guid id, ICurrentUser actor, CancellationToken ct)
    {
        if (!actor.IsSystem && !actor.Roles.Contains("DIRECTOR") && !actor.Permissions.Contains(Permission.CONTRACT_SUBMIT))
            throw new DomainException(SysErrorCode.SYS_FORBIDDEN, "Chỉ Ban Giám đốc mới có quyền ký điện tử hợp đồng.");
        await access.ContractAsync(actor.IsSystem ? null : actor, id, ct);
    }

    public Task OnSigningStartedAsync(Guid id, Guid sessionId, CancellationToken ct) => lifecycle.StartedAsync(id, sessionId, ct);
    public Task OnSignedAsync(Guid id, Guid sessionId, Guid fileId, string sha256, CancellationToken ct) => lifecycle.SignedAsync(id, sessionId, sha256, fileId, ct);
    public Task OnSigningFailedAsync(Guid id, Guid sessionId, string reason, CancellationToken ct) => lifecycle.FailedAsync(id, sessionId, ct);

    private static void Require(ICurrentUser actor, string permission)
    {
        if (!actor.IsSystem && !actor.Permissions.Contains(permission))
            throw new DomainException(SysErrorCode.SYS_FORBIDDEN, permission + " is required");
    }
}

internal sealed class ESignContractSessions(IServiceProvider services) : IContractSigningSessions
{
    public async Task<SigningEvidence?> LatestAsync(Guid contractId, CancellationToken ct)
    {
        // Resolve lazily: F08 -> handler -> lifecycle -> sessions must not form a constructor cycle.
        var signing = services.GetService<ISigningService>()
            ?? throw new DomainException(ContractErrorCode.CTR_INVALID_STATE, "F08 signing service is not enabled");
        var session = await signing.LatestAsync("CONTRACT", contractId, SystemUser.Instance, ct);
        if (session is null) return null;
        if (session.DocumentType != "CONTRACT" || session.DocumentId != contractId || session.Id == Guid.Empty)
            throw new DomainException(ContractErrorCode.CTR_INVALID_STATE, "Signing evidence belongs to a different document");
        var phase = session.Status switch
        {
            "PENDING_SEND" or "SENDING" => SigningPhase.PendingSend,
            "IN_PROGRESS" => SigningPhase.InProgress,
            "PENDING_MANUAL_RETRY" => SigningPhase.PendingManualRetry,
            "SIGNED" => SigningPhase.Signed,
            "FAILED" => SigningPhase.Failed,
            "CANCELLED" => SigningPhase.Cancelled,
            "EXPIRED" => SigningPhase.Expired,
            _ => throw new DomainException(ContractErrorCode.CTR_INVALID_STATE, "Unrecognized F08 signing status")
        };
        return new(session.Id, phase, session.FileSha256, session.SignedFileSha256, session.SignedFileId, session.SignedAt);
    }
}

internal sealed class AddendumSigningHandler(
    ContractDbContext db,
    ContractAccess access,
    AddendumApplier applier,
    ContractSignerResolver signers,
    IBusinessClock clock) : ISignableDocumentHandler
{
    public string DocumentType => "ADDENDUM";

    public async Task<SignableDocument> LoadForSigningAsync(Guid id, CancellationToken ct)
    {
        var a = await access.AddendumForUpdateAsync(null, id, ct);
        var c = await access.ContractAsync(null, a.ContractId, ct);
        var people = a.Status == AddendumStatus.APPROVED && a.RequiresESign && a.SigningState != SigningState.IN_PROGRESS
            ? await signers.ResolveAsync(ct)
            : [];
        return new(DocumentType, a.Id, a.Status.ToString(), a.RequiresESign, c.OwnerDepartmentId, people);
    }

    public async Task CheckReadAsync(Guid id, ICurrentUser actor, CancellationToken ct)
    {
        if (!actor.IsSystem && !actor.Permissions.Contains(Permission.CONTRACT_READ))
            throw new DomainException(SysErrorCode.SYS_FORBIDDEN, Permission.CONTRACT_READ + " is required");
        await access.AddendumAsync(actor.IsSystem ? null : actor, id, ct);
    }

    public async Task CheckSendAsync(Guid id, ICurrentUser actor, CancellationToken ct)
    {
        if (!actor.IsSystem && !actor.Roles.Contains("DIRECTOR") && !actor.Permissions.Contains(Permission.ADDENDUM_SUBMIT))
            throw new DomainException(SysErrorCode.SYS_FORBIDDEN, "Chỉ Ban Giám đốc mới có quyền ký điện tử phụ lục hợp đồng.");
        await access.AddendumAsync(actor.IsSystem ? null : actor, id, ct);
    }

    public async Task OnSigningStartedAsync(Guid id, Guid sessionId, CancellationToken ct)
    {
        var a = await access.AddendumForUpdateAsync(null, id, ct);
        a.BeginSigning(clock.Now());
        await db.SaveChangesAsync(ct);
    }

    public async Task OnSignedAsync(Guid id, Guid sessionId, Guid fileId, string sha256, CancellationToken ct)
    {
        var a = await access.AddendumForUpdateAsync(null, id, ct);
        if (a.Status == AddendumStatus.CANCELLED) return;
        var now = clock.Now();
        a.MarkSigned(now);
        if (a.IsDue(clock.Today()))
        {
            var c = await access.ContractForUpdateAsync(null, a.ContractId, ct);
            await applier.ApplyAsync(a, c, clock.Today(), now, ct);
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task OnSigningFailedAsync(Guid id, Guid sessionId, string reason, CancellationToken ct)
    {
        var a = await access.AddendumForUpdateAsync(null, id, ct);
        if (a.Status == AddendumStatus.APPROVED && a.SigningState != SigningState.SIGNED)
        {
            a.FailSigning(clock.Now());
            await db.SaveChangesAsync(ct);
        }
    }
}
