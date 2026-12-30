using PortFlow.Shared.Audit;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using PortFlow.Contract.Api.Events;
using PortFlow.Customer.Api.Events;
using PortFlow.ESign.Api;
using PortFlow.Pricing.Api;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Events;
using PortFlow.Shared.Outbox;
using PortFlow.Workflow.Api.Events;

namespace PortFlow.Audit;
public static class AuditModule
{
    public static WebApplicationBuilder AddPortFlowAudit(this WebApplicationBuilder builder)
    {
        builder.Services.AddPortFlowDbContext<AuditDbContext>(includeModuleInterceptors: false);
        builder.Services.AddScoped<AuditAppender>();
        builder.Services.AddScoped<IAuditAppender>(sp => sp.GetRequiredService<AuditAppender>());
        builder.Services.AddScoped<AuditQueryService>();
        builder.Services.AddScoped<AuditSaveChangesInterceptor>();
        builder.Services.AddScoped<ISaveChangesInterceptor>(sp => sp.GetRequiredService<AuditSaveChangesInterceptor>());
        builder.Services.AddScoped<AuthorizationDenialRecorder>();
        builder.Services.AddScoped<PortFlow.Identity.Api.IAuthorizationDenialRecorder>(sp => sp.GetRequiredService<AuthorizationDenialRecorder>());
        RegisterAuditListeners(builder.Services);
        return builder;
    }

    private static void RegisterAuditListeners(IServiceCollection services)
    {
        RegisterInline<CustomerCreated>(services);
        RegisterInline<CustomerUpdated>(services);
        RegisterInline<CustomerSuspended>(services);
        RegisterInline<CustomerReactivated>(services);
        RegisterInline<ContractSubmitted>(services);
        RegisterInline<ContractApproved>(services);
        RegisterInline<ContractActivated>(services);
        RegisterInline<ContractCancelled>(services);
        RegisterInline<ContractExpired>(services);
        RegisterInline<AddendumSubmitted>(services);
        RegisterInline<AddendumApproved>(services);
        RegisterInline<AddendumEffective>(services);
        RegisterInline<PriceListSubmitted>(services);
        RegisterInline<PriceListEffective>(services);
        RegisterInline<PriceListSuperseded>(services);
        RegisterInline<PriceListExpired>(services);
        RegisterInline<PriceListRejected>(services);
        RegisterInline<SigningStarted>(services);
        RegisterInline<SigningCompleted>(services);
        RegisterInline<SigningFailed>(services);
        RegisterInline<SigningNeedsManualRetry>(services);
        RegisterInline<ActionDenied>(services);
        RegisterInline<DocumentApproved>(services);
        RegisterInline<DocumentRejected>(services);
        RegisterInline<RevisionRequested>(services);
        RegisterInline<StepAssigned>(services);
        RegisterInline<StepCompleted>(services);
        RegisterInline<WorkflowCancelled>(services);

        services.AddDomainEventListener<CustomerCreated, AuditDomainEventListener<CustomerCreated>>();
        services.AddDomainEventListener<CustomerUpdated, AuditDomainEventListener<CustomerUpdated>>();
        services.AddDomainEventListener<CustomerSuspended, AuditDomainEventListener<CustomerSuspended>>();
        services.AddDomainEventListener<CustomerReactivated, AuditDomainEventListener<CustomerReactivated>>();
        services.AddDomainEventListener<ContractSubmitted, AuditDomainEventListener<ContractSubmitted>>();
        services.AddDomainEventListener<ContractApproved, AuditDomainEventListener<ContractApproved>>();
        services.AddDomainEventListener<ContractActivated, AuditDomainEventListener<ContractActivated>>();
        services.AddDomainEventListener<ContractCancelled, AuditDomainEventListener<ContractCancelled>>();
        services.AddDomainEventListener<ContractExpired, AuditDomainEventListener<ContractExpired>>();
        services.AddDomainEventListener<AddendumSubmitted, AuditDomainEventListener<AddendumSubmitted>>();
        services.AddDomainEventListener<AddendumApproved, AuditDomainEventListener<AddendumApproved>>();
        services.AddDomainEventListener<AddendumEffective, AuditDomainEventListener<AddendumEffective>>();
        services.AddDomainEventListener<PriceListSubmitted, AuditDomainEventListener<PriceListSubmitted>>();
        services.AddDomainEventListener<PriceListEffective, AuditDomainEventListener<PriceListEffective>>();
        services.AddDomainEventListener<PriceListSuperseded, AuditDomainEventListener<PriceListSuperseded>>();
        services.AddDomainEventListener<PriceListExpired, AuditDomainEventListener<PriceListExpired>>();
        services.AddDomainEventListener<PriceListRejected, AuditDomainEventListener<PriceListRejected>>();
        services.AddDomainEventListener<SigningStarted, AuditDomainEventListener<SigningStarted>>();
        services.AddDomainEventListener<SigningCompleted, AuditDomainEventListener<SigningCompleted>>();
        services.AddDomainEventListener<SigningFailed, AuditDomainEventListener<SigningFailed>>();
        services.AddDomainEventListener<SigningNeedsManualRetry, AuditDomainEventListener<SigningNeedsManualRetry>>();
        services.AddDomainEventListener<ActionDenied, AuditDomainEventListener<ActionDenied>>();
        services.AddDomainEventListener<DocumentApproved, AuditDomainEventListener<DocumentApproved>>();
        services.AddDomainEventListener<DocumentRejected, AuditDomainEventListener<DocumentRejected>>();
        services.AddDomainEventListener<RevisionRequested, AuditDomainEventListener<RevisionRequested>>();
        services.AddDomainEventListener<StepAssigned, AuditDomainEventListener<StepAssigned>>();
        services.AddDomainEventListener<StepCompleted, AuditDomainEventListener<StepCompleted>>();
        services.AddDomainEventListener<WorkflowCancelled, AuditDomainEventListener<WorkflowCancelled>>();
    }

    private static void RegisterInline<TEvent>(IServiceCollection services) where TEvent : PortFlow.Shared.Events.IDomainEvent =>
        services.AddScoped<IInlineDomainEventListener>(sp => sp.GetRequiredService<AuditDomainEventListener<TEvent>>());
}
