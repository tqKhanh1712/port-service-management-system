using PortFlow.Shared.Audit;
using PortFlow.Contract.Api.Events;
using PortFlow.Customer.Api.Events;
using PortFlow.ESign.Api;
using PortFlow.Pricing.Api;
using PortFlow.Shared.Events;
using PortFlow.Workflow.Api.Events;

namespace PortFlow.Audit;

/// <summary>
/// Projects public module events into the shared audit timeline. The event publication outbox retries
/// delivery, and SourceEventId makes the projection idempotent.
/// </summary>
public sealed class AuditDomainEventListener<TEvent>(IAuditAppender appender) : IDomainEventListener<TEvent>, IInlineDomainEventListener
    where TEvent : IDomainEvent
{
    public Task HandleAsync(TEvent @event, CancellationToken cancellationToken) =>
        appender.AppendAsync(Map(@event), cancellationToken);

    bool IInlineDomainEventListener.CanHandle(Type eventType) => typeof(TEvent).IsAssignableFrom(eventType);

    Task IInlineDomainEventListener.HandleAsync(IDomainEvent @event, CancellationToken cancellationToken) =>
        @event is TEvent typed
            ? HandleAsync(typed, cancellationToken)
            : throw new ArgumentException($"Expected {typeof(TEvent).Name}, got {@event.GetType().Name}", nameof(@event));

    private static AuditRecord Map(IDomainEvent @event)
    {
        var metadata = @event.Metadata;
        Guid? actorId = metadata.ActorId == Guid.Empty ? null : metadata.ActorId;
        var actorName = string.IsNullOrWhiteSpace(metadata.ActorName) ? "Hệ thống" : metadata.ActorName;

        return @event switch
        {
            CustomerCreated e => Record(e, "CUSTOMER", e.CustomerId, "CUSTOMER", e.CustomerId,
                "CUSTOMER_CREATED", to: e.Snapshot.Status, after: e.Snapshot, payload: new { e.Code, e.Name }),
            CustomerUpdated e => Record(e, "CUSTOMER", e.CustomerId, "CUSTOMER", e.CustomerId,
                "CUSTOMER_UPDATED", from: e.Before.Status, to: e.After.Status, before: e.Before, after: e.After,
                payload: new { e.ChangedFields }),
            CustomerSuspended e => Record(e, "CUSTOMER", e.CustomerId, "CUSTOMER", e.CustomerId,
                "CUSTOMER_SUSPENDED", from: e.Before?.Status ?? "ACTIVE", to: e.After?.Status ?? "SUSPENDED",
                note: e.Reason, before: e.Before, after: e.After, payload: new { e.Code }),
            CustomerReactivated e => Record(e, "CUSTOMER", e.CustomerId, "CUSTOMER", e.CustomerId,
                "CUSTOMER_REACTIVATED", from: e.Before.Status, to: e.After.Status,
                note: e.Reason, before: e.Before, after: e.After),
            ContractSubmitted e => Record(e, "CONTRACT", e.ContractId, "CONTRACT", e.ContractId,
                "CONTRACT_SUBMITTED", to: "SUBMITTED", payload: new { e.Number, e.Revision, e.SubmitterId }),
            ContractApproved e => Record(e, "CONTRACT", e.ContractId, "CONTRACT", e.ContractId,
                "CONTRACT_APPROVED", from: "UNDER_REVIEW", to: "APPROVED", payload: new { e.Number, e.RequiresESign }),
            ContractActivated e => Record(e, "CONTRACT", e.ContractId, "CONTRACT", e.ContractId,
                "CONTRACT_ACTIVATED", from: e.Reason == "EXTENSION" ? "EXPIRED" : "APPROVED", to: "ACTIVE", note: e.Reason,
                payload: new { e.Number, e.CustomerId, e.EffectiveFrom }),
            ContractCancelled e => Record(e, "CONTRACT", e.ContractId, "CONTRACT", e.ContractId,
                "CONTRACT_CANCELLED", to: "CANCELLED", note: e.Reason, payload: new { e.Number }),
            ContractExpired e => Record(e, "CONTRACT", e.ContractId, "CONTRACT", e.ContractId,
                "CONTRACT_EXPIRED", from: "ACTIVE", to: "EXPIRED", payload: new { e.Number, e.EffectiveTo }),
            AddendumSubmitted e => Record(e, "ADDENDUM", e.AddendumId, "CONTRACT", e.ContractId,
                "ADDENDUM_SUBMITTED", to: "SUBMITTED", payload: new { e.Number, e.Type, e.Revision }),
            AddendumApproved e => Record(e, "ADDENDUM", e.AddendumId, "CONTRACT", e.ContractId,
                "ADDENDUM_APPROVED", from: "UNDER_REVIEW", to: "APPROVED", payload: new { e.Number, e.Type }),
            AddendumEffective e => Record(e, "ADDENDUM", e.AddendumId, "CONTRACT", e.ContractId,
                "ADDENDUM_EFFECTIVE", from: "APPROVED", to: "APPLIED", payload: new
                {
                    e.AddendumNumber,
                    e.Type,
                    e.EffectiveFrom,
                    e.NewEffectiveTo,
                    ChangedServiceCount = e.PriceChanges.Count,
                    ChangedServices = e.PriceChanges.Select(x => x.ServiceCode).ToArray(),
                }),
            PriceListSubmitted e => Record(e, "PRICE_LIST", e.PriceListId, "PRICE_LIST", e.PriceListId,
                "PRICE_LIST_SUBMITTED", to: "SUBMITTED", payload: new { e.Code, e.Scope, e.ScopeId, e.ServiceType, e.ListVersion }),
            PriceListEffective e => Record(e, "PRICE_LIST", e.PriceListId, "PRICE_LIST", e.PriceListId,
                "PRICE_LIST_EFFECTIVE", to: "EFFECTIVE", payload: new { e.Code, e.Scope, e.ScopeId, e.ServiceType, e.ListVersion, e.ValidFrom, e.ValidTo, e.PreviousVersionId }),
            PriceListSuperseded e => Record(e, "PRICE_LIST", e.PriceListId, "PRICE_LIST", e.PriceListId,
                "PRICE_LIST_SUPERSEDED", from: "EFFECTIVE", to: "SUPERSEDED", payload: new { e.SupersededById, e.ValidTo }),
            PriceListExpired e => Record(e, "PRICE_LIST", e.PriceListId, "PRICE_LIST", e.PriceListId,
                "PRICE_LIST_EXPIRED", from: "EFFECTIVE", to: "EXPIRED", payload: new { e.ValidTo }),
            PriceListRejected e => Record(e, "PRICE_LIST", e.PriceListId, "PRICE_LIST", e.PriceListId,
                "PRICE_LIST_REJECTED", to: "REJECTED", note: e.Comment),
            SigningStarted e => Record(e, "SIGNING_SESSION", e.SessionId, e.DocumentType, e.DocumentId,
                "SIGNING_STARTED", to: "IN_PROGRESS", payload: new { e.SessionId }),
            SigningCompleted e => Record(e, "SIGNING_SESSION", e.SessionId, e.DocumentType, e.DocumentId,
                "SIGNING_COMPLETED", to: "SIGNED", payload: new { e.SessionId, e.SignedFileId, e.SignedFileSha256 }),
            SigningFailed e => Record(e, "SIGNING_SESSION", e.SessionId, e.DocumentType, e.DocumentId,
                "SIGNING_FAILED", to: "FAILED", note: e.Reason, payload: new { e.SessionId }),
            SigningNeedsManualRetry e => Record(e, "SIGNING_SESSION", e.SessionId, e.DocumentType, e.DocumentId,
                "SIGNING_RETRY_REQUIRED", to: "PENDING_MANUAL_RETRY", note: e.Reason, payload: new { e.SessionId }),
            ActionDenied e => Record(e, "WORKFLOW_STEP", e.StepInstanceId, "WORKFLOW_STEP", e.StepInstanceId,
                "ATTEMPT_DENIED", note: e.Reason, actor: e.UserId),
            DocumentApproved e => Record(e, e.DocumentType, e.DocumentId, e.DocumentType, e.DocumentId,
                "DOCUMENT_APPROVED", to: "APPROVED", payload: new { e.InstanceId, e.SubmitterId, e.RequiresESign }),
            DocumentRejected e => Record(e, e.DocumentType, e.DocumentId, e.DocumentType, e.DocumentId,
                "DOCUMENT_REJECTED", to: "REJECTED", note: e.Comment, actor: e.ActorId, payload: new { e.InstanceId, e.SubmitterId }),
            RevisionRequested e => Record(e, e.DocumentType, e.DocumentId, e.DocumentType, e.DocumentId,
                "REVISION_REQUESTED", to: "REVISION_REQUESTED", note: e.Comment, actor: e.ActorId,
                payload: new { e.InstanceId, e.SubmitterId, e.StepOrder }),
            StepAssigned e => Record(e, "WORKFLOW_INSTANCE", e.InstanceId, e.DocumentType, e.DocumentId,
                "STEP_ASSIGNED", payload: new { e.Round, e.StepOrder, e.StepName, e.AssigneeIds, e.DueAt }),
            StepCompleted e => Record(e, "WORKFLOW_INSTANCE", e.InstanceId, e.DocumentType, e.DocumentId,
                StepAction(e.Decision), from: "PENDING", to: "COMPLETED", note: e.Comment,
                actor: e.ActorId, onBehalfOf: e.OnBehalfOf,
                payload: new { e.Round, e.StepOrder, e.StepName, e.Decision }),
            WorkflowCancelled e => Record(e, "WORKFLOW_INSTANCE", e.InstanceId, e.DocumentType, e.DocumentId,
                "WORKFLOW_CANCELLED", to: "CANCELLED", note: e.Reason),
            _ => throw new InvalidOperationException($"No audit mapping is registered for { @event.GetType().Name }"),
        };

        AuditRecord Record(IDomainEvent source, string entityType, Guid entityId, string rootType, Guid rootId,
            string action, string? from = null, string? to = null, string? note = null, Guid? actor = null,
            Guid? onBehalfOf = null, object? before = null, object? after = null, object? payload = null)
        {
            var effectiveActor = actor is { } explicitActor && explicitActor != Guid.Empty ? explicitActor : actorId;
            var effectiveName = actor is { } && actor == Guid.Empty || effectiveActor is null ? "Hệ thống" : actorName;
            return new(AuditKind.BUSINESS, effectiveActor, effectiveName, entityType, entityId, rootType, rootId,
                action, from, to, note, source.Metadata.CorrelationId, Before: before, After: after, Payload: payload,
                OnBehalfOf: onBehalfOf, SourceEventId: source.Metadata.EventId);
        }
    }

    private static string StepAction(string decision) => decision.ToUpperInvariant() switch
    {
        "APPROVE" or "APPROVED" => "STEP_APPROVED",
        "REJECT" or "REJECTED" => "STEP_REJECTED",
        "REQUEST_REVISION" or "REVISION_REQUESTED" => "REVISION_REQUESTED",
        _ => "STEP_COMPLETED",
    };
}
