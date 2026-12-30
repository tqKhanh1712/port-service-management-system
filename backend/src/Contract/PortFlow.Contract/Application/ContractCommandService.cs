using System.Text.Json;

using Microsoft.EntityFrameworkCore;

using PortFlow.Contract.Api.Events;
using PortFlow.Contract.Domain;
using PortFlow.Contract.Infrastructure;
using PortFlow.Shared.Audit;
using PortFlow.Identity.Api;
using PortFlow.Shared.Attachment;
using PortFlow.Shared.Config;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Events;
using PortFlow.Shared.Id;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Security;
using PortFlow.Shared.Time;
using PortFlow.Workflow.Api;

using ContractEntity = PortFlow.Contract.Domain.Contract;

namespace PortFlow.Contract.Application;

public sealed record SubmittedContract(ContractEntity Contract, WorkflowStartResult Workflow);
public sealed class ContractCommandService(ContractDbContext db, ITransactionRunner tx, ContractNumberGenerator numbers, ContractAccess access, ServiceCodeChecker serviceCodes, ContractCustomerGuard customerGuard, IDocumentTypeQuery documentTypes, IAttachmentService attachments, IWorkflowService workflow, DomainEventPublisher events, EventMetadataFactory metadata, IBusinessClock clock, ContractTimeline timeline, ContractSubmissionPolicy submissions, IAuditAppender audit)
{
    public const string Type = "CONTRACT";
    public Task<ContractEntity> CreateAsync(ICurrentUser actor, ContractDraft draft, CancellationToken ct = default) => tx.ExecuteAsync(async t =>
    {
        if (actor.DepartmentId is null)
            throw new DomainException(SysErrorCode.SYS_FORBIDDEN, "User does not belong to any department");
        await RequireActiveCustomer(draft.CustomerId, t);
        await RequireKnownServices(draft.Services, t);
        var sign = (await documentTypes.GetAsync(Type, t)).RequiresESign;

        var c = ContractEntity.CreateDraft(UuidV7.Next(), await numbers.NextAsync(clock.Today().Year, t), draft, actor.DepartmentId.Value, sign, actor.Id, clock.Now());
        db.Contracts.Add(c);
        await db.SaveChangesAsync(t);
        await audit.AppendAsync(new(AuditKind.BUSINESS, actor.Id, actor.FullName, "CONTRACT", c.Id, "CONTRACT", c.Id,
            "CONTRACT_CREATED", ToStatus: c.Status.ToString(), Payload: c.Snapshot([])), t);
        return c;
    }, ct);
    public Task<ContractEntity> UpdateAsync(ICurrentUser actor, Guid id, long? expected, ContractDraft draft, CancellationToken ct = default) => tx.ExecuteAsync(async t =>
    {
        var c = await access.ContractAsync(actor, id, t);
        RequireVersion(c, expected);
        if (c.CustomerId != draft.CustomerId)
            await RequireActiveCustomer(draft.CustomerId, t);
        await RequireKnownServices(draft.Services, t);
        var before = c.Snapshot([]);
        c.Update(draft, actor.Id, clock.Now());
        await db.SaveChangesAsync(t);
        await audit.AppendAsync(new(AuditKind.BUSINESS, actor.Id, actor.FullName, "CONTRACT", c.Id, "CONTRACT", c.Id,
            "CONTRACT_UPDATED", FromStatus: c.Status.ToString(), ToStatus: c.Status.ToString(), Before: before, After: c.Snapshot([])), t);
        return c;
    }, ct);
    public Task DeleteAsync(ICurrentUser actor, Guid id, CancellationToken ct = default) => tx.ExecuteAsync(async t =>
    {
        var c = await access.ContractAsync(actor, id, t);
        c.EnsureDeletable();
        var before = c.Snapshot([]);
        db.Contracts.Remove(c);
        await db.SaveChangesAsync(t);
        await audit.AppendAsync(new(AuditKind.BUSINESS, actor.Id, actor.FullName, "CONTRACT", c.Id, "CONTRACT", c.Id,
            "CONTRACT_DELETED", FromStatus: c.Status.ToString(), Before: before), t);
    }, ct);
    public Task<SubmittedContract> SubmitAsync(ICurrentUser actor, Guid id, CancellationToken ct = default) => tx.ExecuteAsync(async t =>
    {
        var c = await access.ContractForUpdateAsync(actor, id, t);
        var resubmit = c.Status == ContractStatus.REVISION_REQUESTED;
        var files = await attachments.ListAsync(Type, id, t);
        var submission = await submissions.ResolveAsync(Type, t);
        await RequireActiveCustomer(c.CustomerId, t);
        // The mandatory Customer guard above holds its ACTIVE row lock until this transaction commits.
        ContractSubmitValidator.Validate(c, true, files.Count, await serviceCodes.UnknownOrInactiveAsync(c.Services.Select(s => s.ServiceCode).ToList(), t), submission.IsDefault);
        ContractSubmissionPolicy.Validate(submission, files.Count, ContractSubmissionPolicy.Fields(c));
        c.PinSigningRequirement(submission.RequiresESign);
        var now = clock.Now();
        c.Submit(actor.Id, now);
        var snapshot = c.Snapshot(files.Select(f => f.FileName).ToList());
        snapshot["submitConfig"] = JsonSerializer.Deserialize<JsonElement>(submission.Snapshot(c.Revision));
        db.Versions.Add(new(id, c.Revision, JsonSerializer.Serialize(snapshot, JsonConfig.Options), now, actor.Id));
        // Flush before workflow queries/callbacks, retaining the same DbSession transaction.
        await db.SaveChangesAsync(t);
        WorkflowStartResult started;
        try
        {
            started = resubmit ? await workflow.ResubmitAsync(Type, id, actor.Id, c.ContextVars(), t) : await workflow.StartAsync(new(Type, id, actor.Id, c.ContextVars()), t);
        }
        catch (DomainException ex) when (ex.Code.Code == "WF_ALREADY_RUNNING")
        {
            throw new DomainException(ContractErrorCode.CTR_ALREADY_IN_WORKFLOW);
        }

        await db.SaveChangesAsync(t);
        await events.PublishAsync(new ContractSubmitted(metadata.Create(actor), id, c.Number, c.Revision, actor.Id), t);
        return new SubmittedContract(c, started);
    }, ct);
    public Task<ContractEntity> CancelAsync(ICurrentUser actor, Guid id, string? reason, CancellationToken ct = default) => tx.ExecuteAsync(async t =>
    {
        await access.ContractAsync(actor, id, t);
        var pending = await db.Addenda.AsNoTracking().Where(a => a.ContractId == id && a.Status != AddendumStatus.APPLIED && a.Status != AddendumStatus.REJECTED && a.Status != AddendumStatus.CANCELLED).OrderBy(a => a.Id).Select(a => a.Id).ToListAsync(t);
        // Workflow owns its locks. Never wait for an F04 row while holding those locks: NOWAIT -> rollback/retry.
        await workflow.CancelAsync(Type, id, null, reason, t);
        foreach (var aid in pending) await workflow.CancelAsync("ADDENDUM", aid, null, reason, t);
        var locked = new List<Addendum>();
        foreach (var aid in pending) locked.Add(await access.AddendumForUpdateAsync(actor, aid, t, nowait: true));
        var c = await access.ContractForUpdateAsync(actor, id, t, nowait: true);
        if (await db.Addenda.AnyAsync(a => a.ContractId == id && !pending.Contains(a.Id) && a.Status != AddendumStatus.APPLIED && a.Status != AddendumStatus.REJECTED && a.Status != AddendumStatus.CANCELLED, t))
            throw new DomainException(ContractErrorCode.CTR_VERSION_CONFLICT, "Addendum set changed; retry cancellation");
        if (locked.Any(a => a.Status == AddendumStatus.APPROVED && a.EffectiveFrom <= clock.Today()))
            throw new DomainException(ContractErrorCode.CTR_INVALID_STATE, "Catch up due approved addenda before cancelling");
        var now = clock.Now();
        c.Cancel(reason, actor.Id, now);
        await timeline.CloseAsync(c, t);
        var childCancellations = locked
            .Where(a => a.Status is not (AddendumStatus.APPLIED or AddendumStatus.REJECTED or AddendumStatus.CANCELLED))
            .Select(a => (Addendum: a, Before: a.Status.ToString())).ToArray();
        foreach (var (a, _) in childCancellations)
            a.Cancel($"Contract {c.Number} cancelled", actor.Id, now);
        await db.SaveChangesAsync(t);
        foreach (var (a, before) in childCancellations)
        {
            await audit.AppendAsync(new(AuditKind.BUSINESS, actor.Id, actor.FullName, "ADDENDUM", a.Id,
                "CONTRACT", c.Id, "ADDENDUM_CANCELLED", FromStatus: before, ToStatus: a.Status.ToString(),
                Note: a.CancelReason, Payload: new { a.Number, a.Type }), t);
        }
        await events.PublishAsync(new ContractCancelled(metadata.Create(actor), id, c.Number, c.CancelReason!, actor.Id), t);
        return c;
    }, ct);
    public Task<ContractEntity> CloneAsNewDraftAsync(ICurrentUser actor, Guid id, CancellationToken ct = default) => tx.ExecuteAsync(async t =>
    {
        var source = await access.ContractAsync(actor, id, t);
        await RequireActiveCustomer(source.CustomerId, t);
        var c = source.CloneAsNewDraft(UuidV7.Next(), await numbers.NextAsync(clock.Today().Year, t), actor.DepartmentId ?? source.OwnerDepartmentId, actor.Id, clock.Now());
        db.Contracts.Add(c);
        await db.SaveChangesAsync(t);
        await audit.AppendAsync(new(AuditKind.BUSINESS, actor.Id, actor.FullName, "CONTRACT", c.Id, "CONTRACT", c.Id,
            "CONTRACT_CLONED", ToStatus: c.Status.ToString(), Payload: new { sourceContractId = source.Id, snapshot = c.Snapshot([]) }), t);
        return c;
    }, ct);
    public Task<ContractEntity> PatchMetadataAsync(ICurrentUser actor, Guid id, string? title, IReadOnlySet<string> others, CancellationToken ct = default) => tx.ExecuteAsync(async t =>
    {
        if (others.Count > 0)
            throw new DomainException(ContractErrorCode.CTR_CRITICAL_FIELD_READONLY, $"Fields {string.Join(", ", others)} can only be changed through an addendum");
        var c = await access.ContractAsync(actor, id, t);
        var before = c.Snapshot([]);
        c.PatchTitle(title!, actor.Id, clock.Now());
        await db.SaveChangesAsync(t);
        await audit.AppendAsync(new(AuditKind.BUSINESS, actor.Id, actor.FullName, "CONTRACT", c.Id, "CONTRACT", c.Id,
            "CONTRACT_METADATA_UPDATED", FromStatus: c.Status.ToString(), ToStatus: c.Status.ToString(), Before: before, After: c.Snapshot([])), t);
        return c;
    }, ct);
    private Task RequireActiveCustomer(Guid id, CancellationToken ct) => customerGuard.EnsureCanCreateOrSubmitAsync(id, ct);

    private async Task RequireKnownServices(IReadOnlyList<ServiceRequest> requested, CancellationToken ct)
    {
        var unknown = await serviceCodes.UnknownOrInactiveAsync(requested.Select(s => s.ServiceCode).ToList(), ct);
        if (unknown.Count > 0)
            throw new DomainException(ContractErrorCode.CTR_UNKNOWN_SERVICE, "Service codes not in the catalog or discontinued: " + string.Join(", ", unknown));
    }

    private static void RequireVersion(ContractEntity c, long? expected)
    {
        if (expected is not null && expected != c.Version)
            throw new DomainException(ContractErrorCode.CTR_VERSION_CONFLICT, $"Contract was updated (current version {c.Version}), please reload");
    }
}
