using Microsoft.EntityFrameworkCore;

using PortFlow.Contract.Api.Events;
using PortFlow.Contract.Domain;
using PortFlow.Contract.Infrastructure;
using PortFlow.Customer.Api;
using PortFlow.Shared.Attachment;
using PortFlow.Shared.Audit;
using PortFlow.Shared.Events;
using PortFlow.Shared.Security;
using PortFlow.Shared.Time;
using PortFlow.Workflow.Api;

namespace PortFlow.Contract.Application;

public sealed class ContractApprovalHandler(ContractDbContext db, ContractAccess access, ICustomerQuery customers, IAttachmentService attachments, DomainEventPublisher events, EventMetadataFactory metadata, IBusinessClock clock, ContractDocumentService documents, ContractTimeline timeline, IAuditAppender audit) : IApprovableDocumentHandler
{
    public string DocumentType => "CONTRACT";

    public async Task OnStepStartedAsync(Guid id, int order, CancellationToken ct)
    {
        var c = await access.ContractForUpdateAsync(null, id, ct);
        c.MarkUnderReview(clock.Now());
        await db.SaveChangesAsync(ct);
    }

    public async Task OnApprovedAsync(Guid id, ApprovalOutcome outcome, CancellationToken ct)
    {
        var c = await access.ContractForUpdateAsync(null, id, ct);
        var now = clock.Now();
        if (c.RequiresESign != outcome.RequiresESign)
            throw new PortFlow.Shared.Domain.DomainException(ContractErrorCode.CTR_INVALID_STATE, "Cấu hình yêu cầu ký điện tử đã thay đổi sau khi trình duyệt. Vui lòng giữ nguyên cấu hình lúc trình hoặc trả về chỉnh sửa để trình lại.");
        var version = await db.Versions.AsNoTracking().SingleOrDefaultAsync(v => v.ContractId == id && v.Revision == c.Revision, ct)
            ?? throw ContractTimeline.Missing("Submitted revision snapshot is missing");
        using (var submitted = System.Text.Json.JsonDocument.Parse(version.SnapshotJson))
        {
            if (!submitted.RootElement.TryGetProperty("submitConfig", out var config)) throw ContractTimeline.Missing("Submitted configuration snapshot is missing; resubmit is required");
            ContractSubmissionPolicy.Validate(ContractSubmissionPolicy.Read(config.GetRawText()), (await attachments.ListAsync(DocumentType, id, ct)).Count, ContractSubmissionPolicy.Fields(c));
        }
        c.MarkApproved(outcome.RequiresESign, now);
        // Dọn các tệp nháp bị trùng/ghi đè cũ hơn trên server trước khi khóa cứng bản chính an toàn
        var cleanedDraftFiles = await attachments.CleanupSupersededDraftsAsync(DocumentType, id, ct);
        await documents.FreezeContractAsync(c, now, ct);
        db.Terms.Add(ContractTerms.SnapshotOf(c, c.EffectiveFrom, null, now));
        await attachments.LockAllAsync(DocumentType, id, ct);
        if (cleanedDraftFiles > 0)
        {
            await audit.AppendAsync(new(AuditKind.BUSINESS, SystemUser.SystemId, "Hệ thống PortFlow",
                DocumentType, id, DocumentType, id, "DRAFT_FILES_CLEANED",
                Note: $"Đã dọn {cleanedDraftFiles} tệp nháp thừa trên máy chủ; khóa cứng bản chính revision {c.Revision} kèm SHA-256.",
                Payload: new { cleanedDraftFiles, c.Revision }), ct);
        }
        await events.PublishAsync(new ContractApproved(metadata.Create(), id, c.Number, outcome.RequiresESign), ct);
        if (c.CanActivate(clock.Today()))
        {
            c.Activate(clock.Today(), now);
            await timeline.ActivateAsync(c, now, ct);
            await events.PublishAsync(new ContractActivated(metadata.Create(), id, c.Number, c.CustomerId, c.EffectiveFrom, "ON_APPROVAL"), ct);
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task OnRejectedAsync(Guid id, string? comment, CancellationToken ct)
    {
        var c = await access.ContractForUpdateAsync(null, id, ct);
        c.MarkRejected(clock.Now());
        await db.SaveChangesAsync(ct);
    }

    public async Task OnRevisionRequestedAsync(Guid id, string? comment, CancellationToken ct)
    {
        var c = await access.ContractForUpdateAsync(null, id, ct);
        c.MarkRevisionRequested(clock.Now());
        await db.SaveChangesAsync(ct);
    }

    public async Task<DocumentSummary> SummarizeAsync(Guid id, CancellationToken ct)
    {
        var c = await access.ContractAsync(null, id, ct);
        return new(c.Number, c.Title, (await customers.GetSummaryAsync(c.CustomerId, ct))?.Name, c.Value, c.Currency);
    }
}

public sealed class AddendumApprovalHandler(AddendumRules rules, ContractDbContext db, ContractAccess access, AddendumApplier applier, ICustomerQuery customers, IAttachmentService attachments, DomainEventPublisher events, EventMetadataFactory metadata, IBusinessClock clock, ContractDocumentService documents) : IApprovableDocumentHandler
{
    public string DocumentType => "ADDENDUM";

    public async Task OnStepStartedAsync(Guid id, int order, CancellationToken ct)
    {
        var a = await access.AddendumForUpdateAsync(null, id, ct);
        var parent = await access.ContractForUpdateAsync(null, a.ContractId, ct);
        if (parent.Status == ContractStatus.CANCELLED) throw new PortFlow.Shared.Domain.DomainException(AddendumErrorCode.ADD_CONTRACT_NOT_ELIGIBLE, "Hợp đồng gốc đã bị hủy.");
        a.MarkUnderReview(clock.Now());
        await db.SaveChangesAsync(ct);
    }

    public async Task OnApprovedAsync(Guid id, ApprovalOutcome outcome, CancellationToken ct)
    {
        var a = await access.AddendumForUpdateAsync(null, id, ct);
        var parent = await access.ContractForUpdateAsync(null, a.ContractId, ct);
        if (parent.Status == ContractStatus.CANCELLED) throw new PortFlow.Shared.Domain.DomainException(AddendumErrorCode.ADD_CONTRACT_NOT_ELIGIBLE, "Hợp đồng gốc đã bị hủy.");
        var now = clock.Now();
        await rules.ValidateAsync(parent, a.Id, a.Changes, a.EffectiveFrom, clock.Today(), true, ct);
        var submitted = ContractSubmissionPolicy.Read(a.SubmitConfigSnapshot);
        if (submitted.RequiresESign != outcome.RequiresESign)
            throw new PortFlow.Shared.Domain.DomainException(AddendumErrorCode.ADD_INVALID_STATE, "Cấu hình yêu cầu ký điện tử của phụ lục đã thay đổi sau khi trình duyệt. Vui lòng giữ nguyên cấu hình lúc trình hoặc trả về chỉnh sửa để trình lại.");
        var requiresESign = outcome.RequiresESign;
        ContractSubmissionPolicy.Validate(submitted, (await attachments.ListAsync(DocumentType, id, ct)).Count, ContractSubmissionPolicy.Fields(a));
        a.MarkApproved(now, requiresESign);
        // Dọn tệp nháp thừa trước khi khóa bản chính
        await attachments.CleanupSupersededDraftsAsync(DocumentType, id, ct);
        // Preserve the parent values used for the original before an immediately due addendum mutates them.
        var c = await access.ContractAsync(null, a.ContractId, ct);
        await documents.FreezeAddendumAsync(a, c, now, ct);
        await attachments.LockAllAsync(DocumentType, id, ct);
        await events.PublishAsync(new AddendumApproved(metadata.Create(), id, a.ContractId, a.Number, a.Type.ToString()), ct);
        if (a.IsDue(clock.Today()))
            await applier.ApplyAsync(a, await access.ContractForUpdateAsync(null, a.ContractId, ct), clock.Today(), now, ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task OnRejectedAsync(Guid id, string? comment, CancellationToken ct)
    {
        var a = await access.AddendumForUpdateAsync(null, id, ct);
        var parent = await access.ContractForUpdateAsync(null, a.ContractId, ct);
        if (parent.Status == ContractStatus.CANCELLED) throw new PortFlow.Shared.Domain.DomainException(AddendumErrorCode.ADD_CONTRACT_NOT_ELIGIBLE, "Hợp đồng gốc đã bị hủy.");
        a.MarkRejected(clock.Now());
        await db.SaveChangesAsync(ct);
    }

    public async Task OnRevisionRequestedAsync(Guid id, string? comment, CancellationToken ct)
    {
        var a = await access.AddendumForUpdateAsync(null, id, ct);
        var parent = await access.ContractForUpdateAsync(null, a.ContractId, ct);
        if (parent.Status == ContractStatus.CANCELLED) throw new PortFlow.Shared.Domain.DomainException(AddendumErrorCode.ADD_CONTRACT_NOT_ELIGIBLE, "Hợp đồng gốc đã bị hủy.");
        a.MarkRevisionRequested(clock.Now());
        await db.SaveChangesAsync(ct);
    }

    public async Task<DocumentSummary> SummarizeAsync(Guid id, CancellationToken ct)
    {
        var a = await access.AddendumAsync(null, id, ct);
        var c = await access.ContractAsync(null, a.ContractId, ct);
        var typeLabel = a.Type switch
        {
            AddendumType.EXTENSION => "Gia hạn hợp đồng",
            AddendumType.PRICE_CHANGE => "Điều chỉnh đơn giá",
            AddendumType.SERVICE_ADDITION => "Bổ sung dịch vụ",
            AddendumType.PAYMENT_TERMS => "Điều khoản thanh toán",
            _ => a.Type.ToString(),
        };
        return new(a.Number, $"Phụ lục {typeLabel} – {c.Title}", (await customers.GetSummaryAsync(c.CustomerId, ct))?.Name, c.Value, c.Currency);
    }
}