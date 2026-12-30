using Microsoft.Extensions.Options;
using PortFlow.ESign.Api;
using PortFlow.ESign.Infrastructure;
using PortFlow.Shared.Events;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Security;
using PortFlow.Workflow.Api.Events;

namespace PortFlow.ESign.Application;

public sealed class ApprovedSigningListener(ISigningService signing, SigningHandlers handlers, SigningRepository repo,
    ITransactionRunner tx, IOptions<SigningOptions> options) : IDomainEventListener<DocumentApproved>
{
    public Task HandleAsync(DocumentApproved e, CancellationToken ct) => tx.ExecuteAsync(async token =>
    {
        if (!e.RequiresESign || options.Value.RequireOtp) return;
        var document = await handlers.Get(e.DocumentType).LoadForSigningAsync(e.DocumentId, token);
        var inserted = await repo.ExecuteAsync("INSERT INTO esign.approval_receipt(instance_id) VALUES(@InstanceId) ON CONFLICT DO NOTHING", new { e.InstanceId }, token);
        if (inserted == 0) return;
        if (!document.RequiresESign || document.Status != "APPROVED") return;
        // A manual request can beat delivery of the approval event.
        // A delayed approval must not silently undo a user's cancellation or retry a failed manual request.
        if ((await repo.QueryAsync("WHERE document_type=@DocumentType AND document_id=@DocumentId LIMIT 1", new { e.DocumentType, e.DocumentId }, token)).Count == 0)
            await signing.RequestAsync(e.DocumentType, e.DocumentId, SystemUser.Instance, token);
    }, ct);
}
