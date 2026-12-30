using Microsoft.EntityFrameworkCore;

using NodaTime;

using PortFlow.Contract.Api;
using PortFlow.Contract.Domain;
using PortFlow.Contract.Infrastructure;
using PortFlow.Customer.Api;
using PortFlow.Identity.Api;
using PortFlow.Shared.Attachment;
using PortFlow.Shared.Security;
using PortFlow.Shared.Time;
using PortFlow.Workflow.Api;

using ContractEntity = PortFlow.Contract.Domain.Contract;

namespace PortFlow.Contract.Application;

public sealed record Person(Guid Id, string? FullName);
public sealed record CurrentStep(Guid InstanceId, string WorkflowStatus, int Round, int? Order, string? Name, IReadOnlyList<Person> Assignees, int TotalSteps, int DoneSteps);
public sealed record ContractListItem(ContractSummary Contract, string? CustomerName, int Revision, Instant UpdatedAt, CurrentStep? Workflow);
public sealed record ContractListPage(IReadOnlyList<ContractListItem> Items, long Total);
public sealed record ContractDetail(ContractEntity Contract, string? CustomerName, string? CustomerStatus, IReadOnlyList<string> AllowedActions, CurrentStep? Workflow, ContractTermsDto? CurrentTerms, IReadOnlyList<AttachmentRef> Attachments);
public sealed record HistoryItem(Instant At, string Action, Guid ActorId, string? ActorName, int? StepOrder, string? StepName, int Round, string? Comment);
public sealed record VersionItem(int Revision, Instant SubmittedAt, Guid SubmittedBy);
public sealed class ContractViewService(ContractAccess access, ContractReadRepository reads, ContractDbContext db, IContractQuery query, ICustomerQuery customers, IWorkflowService workflow, IAttachmentService attachments, IUserDirectory users, IBusinessClock clock, ExtensionPolicy extensionPolicy, ContractSubmissionPolicy submissions, ServiceCodeChecker codes)
{
    public async Task<ContractListPage> ListAsync(ICurrentUser user, ContractReadRepository.Filter filter, int page, int size, CancellationToken ct = default)
    {
        var result = await reads.SearchAsync(filter, await access.DepartmentFilterAsync(user, ct), clock.Today(), page, size, ct);
        var ids = result.Rows.Select(r => r.Summary.Id).ToList();
        var progress = await workflow.ProgressOfAsync("CONTRACT", ids, ct);
        var names = await customers.GetSummariesAsync(result.Rows.Select(r => r.Summary.CustomerId).ToList(), ct);
        var people = await users.FullNamesAsync(progress.Values.SelectMany(p => p.CurrentAssignees).Distinct(), ct);
        return new(result.Rows.Select(r => new ContractListItem(r.Summary, names.GetValueOrDefault(r.Summary.CustomerId)?.Name, r.Revision, r.UpdatedAt, progress.TryGetValue(r.Summary.Id, out var p) ? Step(p, people) : null)).ToList(), result.Total);
    }

    public async Task<ContractDetail> DetailAsync(ICurrentUser user, Guid id, CancellationToken ct = default)
    {
        var c = await access.ContractAsync(user, id, ct);
        var p = await workflow.ProgressOfAsync("CONTRACT", id, ct);
        var names = await users.FullNamesAsync(p?.CurrentAssignees ?? [], ct);
        var customer = await customers.GetSummaryAsync(c.CustomerId, ct);
        var files = await attachments.ListAsync("CONTRACT", id, ct);
        var actions = AllowedActions(c, user, clock.Today(), extensionPolicy).ToList();
        if (actions.Contains("SUBMIT"))
        {
            try
            {
                var config = await submissions.ResolveAsync("CONTRACT", ct);
                ContractSubmissionPolicy.Validate(config, files.Count, ContractSubmissionPolicy.Fields(c));
                ContractSubmitValidator.Validate(c, customer?.Status == "ACTIVE", files.Count, await codes.UnknownOrInactiveAsync(c.Services.Select(s => s.ServiceCode).ToList(), ct), config.IsDefault);
            }
            catch (PortFlow.Shared.Domain.DomainException ex) when (ex.Code.Code.StartsWith("CTR_", StringComparison.Ordinal)) { actions.Remove("SUBMIT"); }
        }
        if (customer?.Status != "ACTIVE") { actions.Remove("SUBMIT"); actions.Remove("CLONE"); }
        if (c.Status == ContractStatus.EXPIRED && await db.Addenda.AnyAsync(a => a.ContractId == id && a.Type == AddendumType.EXTENSION && (a.Status == AddendumStatus.APPROVED || a.Status == AddendumStatus.SUBMITTED || a.Status == AddendumStatus.UNDER_REVIEW || a.Status == AddendumStatus.REVISION_REQUESTED), ct)) actions.Remove("CREATE_ADDENDUM");
        var unavailable = await db.Addenda.AnyAsync(a => a.ContractId == id && a.Status == AddendumStatus.APPROVED && a.EffectiveFrom <= clock.Today(), ct)
            || await db.Terms.AnyAsync(t => t.ContractId == id && t.ApplySequence == null, ct);
        return new(c, customer?.Name, customer?.Status, actions, p is null ? null : Step(p, names), unavailable ? null : await query.GetTermsAtAsync(id, null, ct), files);
    }

    public async Task<IReadOnlyList<HistoryItem>> HistoryAsync(ICurrentUser user, Guid id, CancellationToken ct = default)
    {
        await access.ContractAsync(user, id, ct);
        var actions = await workflow.HistoryOfAsync("CONTRACT", id, ct);
        var submitted = await db.Versions.AsNoTracking().Where(v => v.ContractId == id).OrderBy(v => v.Revision).ToListAsync(ct);
        var names = await users.FullNamesAsync(actions.Select(a => a.ActorId).Concat(submitted.Select(v => v.SubmittedBy)).Distinct(), ct);
        return submitted.Select(v => new HistoryItem(v.SubmittedAt, "SUBMIT", v.SubmittedBy, names.GetValueOrDefault(v.SubmittedBy), null, null, v.Revision, null)).Concat(actions.Select(a => new HistoryItem(a.At, a.Action, a.ActorId, names.GetValueOrDefault(a.ActorId), a.StepOrder, a.StepName, a.Round, a.Comment))).OrderBy(h => h.At).ToList();
    }

    public async Task<IReadOnlyList<VersionItem>> VersionsAsync(ICurrentUser user, Guid id, CancellationToken ct = default)
    {
        await access.ContractAsync(user, id, ct);
        return await db.Versions.AsNoTracking().Where(v => v.ContractId == id).OrderBy(v => v.Revision).Select(v => new VersionItem(v.Revision, v.SubmittedAt, v.SubmittedBy)).ToListAsync(ct);
    }

    public async Task<ContractVersionDiffDto> DiffAsync(ICurrentUser user, Guid id, int from, int to, CancellationToken ct = default)
    {
        await access.ContractAsync(user, id, ct);
        return await query.GetVersionDiffAsync(id, from, to, ct);
    }

    public async Task<ContractTermsDto?> TermsAtAsync(ICurrentUser user, Guid id, LocalDate? date, CancellationToken ct = default)
    {
        await access.ContractAsync(user, id, ct);
        return await query.GetTermsAtAsync(id, date, ct);
    }

    public static IReadOnlyList<string> AllowedActions(ContractEntity c, ICurrentUser u, LocalDate today, ExtensionPolicy policy)
    {
        var a = new List<string>();
        var s = c.Status;
        bool Has(string p) => u.Permissions.Contains(p);
        // REVISION_REQUESTED: workflow chỉ cho người gửi sửa & gửi lại (WF_NOT_SUBMITTER) → ẩn nút với người khác
        var mayEdit = s != ContractStatus.REVISION_REQUESTED || c.SubmitterId == u.Id;
        if (s.Editable() && mayEdit && Has("Contract.Update"))
        {
            a.Add("UPDATE");
            a.Add("UPLOAD_ATTACHMENT");
        }

        if (s.Editable() && mayEdit && Has("Contract.Submit"))
            a.Add("SUBMIT");
        if (Has("Contract.Cancel") && (s is ContractStatus.DRAFT or ContractStatus.APPROVED or ContractStatus.ACTIVE || s.InReview()))
            a.Add("CANCEL");
        if (s == ContractStatus.DRAFT && c.Revision == 0 && Has("Contract.Create"))
            a.Add("DELETE");
        if (s is ContractStatus.REJECTED or ContractStatus.EXPIRED or ContractStatus.CANCELLED && Has("Contract.Clone"))
            a.Add("CLONE");
        if (Has("Addendum.Create"))
        {
            bool Eligible(AddendumType type)
            {
                try { c.EnsureCanAddAddendum(type, today < c.EffectiveFrom ? c.EffectiveFrom : today, today, policy); return true; }
                catch (PortFlow.Shared.Domain.DomainException) { return false; }
            }
            if (Eligible(AddendumType.PAYMENT_TERMS) || Eligible(AddendumType.EXTENSION)) a.Add("CREATE_ADDENDUM");
        }
        if (s is ContractStatus.APPROVED or ContractStatus.ACTIVE && Has("Contract.Update"))
            a.Add("PATCH_METADATA");
        return a;
    }

    private static CurrentStep Step(WorkflowProgress p, IReadOnlyDictionary<Guid, string> names) => new(p.InstanceId, p.Status, p.Round, p.CurrentStepOrder, p.CurrentStepName, p.CurrentAssignees.Select(id => new Person(id, names.GetValueOrDefault(id))).ToList(), p.TotalSteps, p.DoneSteps);
}