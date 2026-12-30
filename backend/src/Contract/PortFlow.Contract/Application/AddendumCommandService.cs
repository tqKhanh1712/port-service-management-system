using System.Text.Json;

using Microsoft.EntityFrameworkCore;

using NodaTime;

using PortFlow.Contract.Api.Events;
using PortFlow.Contract.Domain;
using PortFlow.Contract.Infrastructure;
using PortFlow.Shared.Audit;
using PortFlow.Customer.Api;
using PortFlow.Identity.Api;
using PortFlow.Shared.Config;
using PortFlow.Shared.Attachment;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Events;
using PortFlow.Shared.Id;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Security;
using PortFlow.Shared.Time;
using PortFlow.Workflow.Api;

using ContractEntity = PortFlow.Contract.Domain.Contract;

namespace PortFlow.Contract.Application;

public sealed record AddendumSubmitBlock(string ErrorCode, string Detail);
public sealed record SubmittedAddendum(Addendum Addendum, WorkflowStartResult Workflow);
public sealed class AddendumCommandService(ContractDbContext db, ITransactionRunner tx, ContractAccess access, IWorkflowService workflow, DomainEventPublisher events, EventMetadataFactory metadata, IBusinessClock clock, AddendumRules rules, ContractSubmissionPolicy submissions, IAttachmentService attachments, IAuditAppender audit)
{
    public const string Type = "ADDENDUM";
    public Task<Addendum> CreateAsync(ICurrentUser actor, Guid contractId, AddendumType? type, LocalDate? from, Dictionary<string, JsonElement>? raw, CancellationToken ct = default) => tx.ExecuteAsync(async t =>
    {
        var c = await access.ContractForUpdateAsync(actor, contractId, t);
        var changes = AddendumChangesJson.FromRequest(type, raw);
        if (from is null)
            throw new DomainException(AddendumErrorCode.ADD_INVALID_CHANGES, "Missing effective date");
        await rules.ValidateAsync(c, null, changes, from.Value, clock.Today(), false, t);
        if (type == AddendumType.EXTENSION && await db.Addenda.AnyAsync(a => a.ContractId == contractId && a.Type == AddendumType.EXTENSION && (a.Status == AddendumStatus.SUBMITTED || a.Status == AddendumStatus.UNDER_REVIEW || a.Status == AddendumStatus.REVISION_REQUESTED || a.Status == AddendumStatus.APPROVED), t))
            throw new DomainException(AddendumErrorCode.ADD_EXTENSION_PENDING);
        var seq = (await db.Addenda.Where(a => a.ContractId == contractId).MaxAsync(a => (int?)a.Seq, t) ?? 0) + 1;
        var addendum = Addendum.CreateDraft(UuidV7.Next(), c, seq, from.Value, changes, actor.Id, clock.Now());
        db.Addenda.Add(addendum);
        await db.SaveChangesAsync(t);
        await audit.AppendAsync(new(AuditKind.BUSINESS, actor.Id, actor.FullName, "ADDENDUM", addendum.Id, "CONTRACT", c.Id,
            "ADDENDUM_CREATED", ToStatus: addendum.Status.ToString(), Payload: new { addendum.Number, addendum.Type, addendum.EffectiveFrom, addendum.ChangesJson }), t);
        return addendum;
    }, ct);
    public Task<Addendum> UpdateAsync(ICurrentUser actor, Guid id, long? expected, LocalDate? from, Dictionary<string, JsonElement>? raw, CancellationToken ct = default) => tx.ExecuteAsync(async t =>
    {
        var a = await access.AddendumForUpdateAsync(actor, id, t);
        if (expected is not null && expected != a.Version)
            throw new DomainException(ContractErrorCode.CTR_VERSION_CONFLICT, "Addendum was updated, please reload");
        var c = await access.ContractForUpdateAsync(actor, a.ContractId, t);
        var changes = AddendumChangesJson.FromRequest(a.Type, raw);
        if (from is null)
            throw new DomainException(AddendumErrorCode.ADD_INVALID_CHANGES, "Missing effective date");
        await rules.ValidateAsync(c, a.Id, changes, from.Value, clock.Today(), a.Status == AddendumStatus.REVISION_REQUESTED, t);
        var before = new { a.EffectiveFrom, a.ChangesJson, Status = a.Status.ToString() };
        a.Update(from.Value, changes, actor.Id, clock.Now());
        await db.SaveChangesAsync(t);
        await audit.AppendAsync(new(AuditKind.BUSINESS, actor.Id, actor.FullName, "ADDENDUM", a.Id, "CONTRACT", c.Id,
            "ADDENDUM_UPDATED", FromStatus: a.Status.ToString(), ToStatus: a.Status.ToString(), Before: before,
            After: new { a.EffectiveFrom, a.ChangesJson, Status = a.Status.ToString() }), t);
        return a;
    }, ct);
    public Task<SubmittedAddendum> SubmitAsync(ICurrentUser actor, Guid id, CancellationToken ct = default) => tx.ExecuteAsync(async t =>
    {
        var a = await access.AddendumForUpdateAsync(actor, id, t);
        var c = await access.ContractForUpdateAsync(actor, a.ContractId, t);
        await rules.ValidateAsync(c, a.Id, a.Changes, a.EffectiveFrom, clock.Today(), true, t);
        var submission = await submissions.ResolveAsync(Type, t);
        ContractSubmissionPolicy.Validate(submission, (await attachments.ListAsync(Type, id, t)).Count, ContractSubmissionPolicy.Fields(a));
        var resubmit = a.Status == AddendumStatus.REVISION_REQUESTED;
        a.Submit(actor.Id, clock.Now());
        a.CaptureSubmitConfig(submission.Snapshot(a.Revision));
        await db.SaveChangesAsync(t);
        WorkflowStartResult started;
        try
        {
            started = resubmit ? await workflow.ResubmitAsync(Type, id, actor.Id, a.ContextVars(c), t) : await workflow.StartAsync(new(Type, id, actor.Id, a.ContextVars(c)), t);
        }
        catch (DomainException ex) when (ex.Code.Code == "WF_ALREADY_RUNNING")
        {
            throw new DomainException(AddendumErrorCode.ADD_ALREADY_IN_WORKFLOW);
        }

        await db.SaveChangesAsync(t);
        await events.PublishAsync(new AddendumSubmitted(metadata.Create(actor), id, c.Id, a.Number, a.Type.ToString(), a.Revision), t);
        return new SubmittedAddendum(a, started);
    }, ct);
    public Task<Addendum> CancelAsync(ICurrentUser actor, Guid id, string? reason, CancellationToken ct = default) => tx.ExecuteAsync(async t =>
    {
        await access.AddendumAsync(actor, id, t);
        await workflow.CancelAsync(Type, id, null, reason, t);
        var a = await access.AddendumForUpdateAsync(actor, id, t, nowait: true);
        var parent = await access.ContractForUpdateAsync(actor, a.ContractId, t, nowait: true);
        if (parent.Status == ContractStatus.CANCELLED || a.Status is AddendumStatus.APPROVED or AddendumStatus.APPLIED)
            throw new DomainException(AddendumErrorCode.ADD_INVALID_STATE, "An approved/applied addendum cannot be cancelled separately");
        var from = a.Status.ToString();
        a.Cancel(reason, actor.Id, clock.Now());
        await db.SaveChangesAsync(t);
        await audit.AppendAsync(new(AuditKind.BUSINESS, actor.Id, actor.FullName, "ADDENDUM", a.Id, "CONTRACT", parent.Id,
            "ADDENDUM_CANCELLED", FromStatus: from, ToStatus: a.Status.ToString(), Note: a.CancelReason,
            Payload: new { a.Number, a.Type }), t);
        return a;
    }, ct);
    public async Task<IReadOnlyList<Addendum>> ListForContractAsync(ICurrentUser actor, Guid id, CancellationToken ct = default)
    {
        await access.ContractAsync(actor, id, ct);
        return await db.Addenda.Where(a => a.ContractId == id).OrderBy(a => a.Seq).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<Addendum>> ListAccessibleAsync(ICurrentUser actor, string? q, int size, CancellationToken ct = default)
    {
        var dept = await access.DepartmentFilterAsync(actor, ct);
        var query = from a in db.Addenda.AsNoTracking()
                    join c in db.Contracts.AsNoTracking() on a.ContractId equals c.Id
                    where dept == null || c.OwnerDepartmentId == dept
                    select a;
        if (!string.IsNullOrWhiteSpace(q))
        {
            var pattern = $"%{q.Trim()}%";
            query = query.Where(a => EF.Functions.ILike(a.Number, pattern));
        }
        return await query.OrderByDescending(a => a.UpdatedAt)
            .Take(Math.Clamp(size, 1, 100))
            .ToListAsync(ct);
    }

    public Task<Addendum> GetAsync(ICurrentUser actor, Guid id, CancellationToken ct = default) => access.AddendumAsync(actor, id, ct);
    public async Task<(IReadOnlyList<string> Actions, AddendumSubmitBlock? SubmitBlock)> ActionsAsync(
        Addendum a, ICurrentUser user, int attachmentCount, CancellationToken ct)
    {
        var parent = await access.ContractAsync(user, a.ContractId, ct);
        if (parent.Status == ContractStatus.CANCELLED) return ([], null);
        var actions = AllowedActions(a, user).ToList();
        if (actions.Contains("SUBMIT"))
        {
            try
            {
                await rules.ValidateAsync(parent, a.Id, a.Changes, a.EffectiveFrom, clock.Today(), true, ct);
                var config = await submissions.ResolveAsync(Type, ct);
                ContractSubmissionPolicy.Validate(config, attachmentCount, ContractSubmissionPolicy.Fields(a));
            }
            catch (DomainException ex) when (ex.Code.Code.StartsWith("ADD_", StringComparison.Ordinal) ||
                ex.Code.Code.StartsWith("CTR_", StringComparison.Ordinal) ||
                ex.Code.Code.StartsWith("PRC_", StringComparison.Ordinal) ||
                ex.Code.Code == SysErrorCode.SYS_VALIDATION.Code)
            {
                actions.Remove("SUBMIT");
                return (actions, new(ex.Code.Code, ex.Message));
            }
        }
        return (actions, null);
    }
    public static IReadOnlyList<string> AllowedActions(Addendum a, ICurrentUser user)
    {
        var actions = new List<string>();
        var mayEdit = a.Status != AddendumStatus.REVISION_REQUESTED || a.SubmitterId == user.Id;
        if (a.Status.Editable() && mayEdit && user.Permissions.Contains("Addendum.Create"))
        {
            actions.Add("UPDATE");
            actions.Add("UPLOAD_ATTACHMENT");
        }

        if (a.Status.Editable() && mayEdit && user.Permissions.Contains("Addendum.Submit"))
            actions.Add("SUBMIT");
        if (user.Permissions.Contains("Addendum.Create") && a.Status is AddendumStatus.DRAFT or AddendumStatus.SUBMITTED or AddendumStatus.UNDER_REVIEW or AddendumStatus.REVISION_REQUESTED)
            actions.Add("CANCEL");
        return actions;
    }
}
