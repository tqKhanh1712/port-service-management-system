using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

using PortFlow.Contract.Api;
using PortFlow.Contract.Application;
using PortFlow.Contract.Domain;
using PortFlow.Contract.Infrastructure;
using PortFlow.Contract.Infrastructure.Pdf;
using PortFlow.Customer.Api;
using PortFlow.Customer.Api.Events;
using PortFlow.ESign.Api;
using PortFlow.Identity.Api;
using PortFlow.Shared.Attachment;
using PortFlow.Shared.Outbox;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Scheduling;
using PortFlow.Workflow.Api;

namespace PortFlow.Contract;

public static class ContractModule
{
    public static WebApplicationBuilder AddPortFlowContract(this WebApplicationBuilder builder)
    {
        var s = builder.Services;
        s.AddPortFlowDbContext<ContractDbContext>();
        s.AddSingleton<IConstraintErrorMapping, ContractConstraintErrorMapping>();
        s.AddSingleton(new ExtensionPolicy(builder.Configuration.GetValue("Portflow:Contract:Extension:MaxDaysBeforeExpiry", 90), builder.Configuration.GetValue("Portflow:Contract:Extension:MaxDaysAfterExpiry", 30)));
        s.AddScoped<ContractAccess>();
        s.AddScoped<ServiceCodeChecker>();
        s.AddScoped<ContractReadRepository>();
        s.AddScoped<ContractNumberGenerator>();
        s.AddScoped<ContractCommandService>();
        s.AddScoped<AddendumCommandService>();
        s.AddScoped<AddendumApplier>();
        s.AddScoped<AddendumRules>();
        s.AddScoped<IPriceChangePreflight, PricingPreflightAdapter>();
        s.AddScoped<ContractTimeline>();
        s.AddScoped<ContractSubmissionPolicy>();
        s.AddScoped<ISubmitRequirementsSource, IdentitySubmitRequirementsAdapter>();
        s.AddScoped<ContractSigningLifecycle>();
        s.AddScoped<ContractSignerResolver>();
        s.AddScoped<IContractSigningSessions, ESignContractSessions>();
        s.AddScoped<ISignableDocumentHandler, ContractSigningHandler>();
        s.AddScoped<ISignableDocumentHandler, AddendumSigningHandler>();
        s.AddScoped<ContractViewService>();
        s.AddScoped<ContractDocumentService>();
        s.AddSingleton<PdfDocumentWriter>();
        s.AddSingleton<IPdfDocumentWriter>(sp => sp.GetRequiredService<PdfDocumentWriter>());
        s.AddScoped<IContractQuery, ContractQueryService>();
        s.AddScoped<ContractTargetQuery>();
        s.AddScoped<IPriceAddendumQuery, PriceAddendumService>();
        s.AddScoped<IContractLifecycleService, ContractLifecycleService>();
        s.AddScoped<IApprovableDocumentHandler, ContractApprovalHandler>();
        s.AddScoped<IApprovableDocumentHandler, AddendumApprovalHandler>();
        s.AddScoped<IAttachmentAccessPolicy, ContractAttachmentPolicy>();
        s.AddScoped<IAttachmentAccessPolicy, AddendumAttachmentPolicy>();
        s.AddScoped<IScopeResolver, ContractScopeResolver>();
        s.AddScoped<IScopeResolver, AddendumScopeResolver>();
        s.AddScoped<IDocumentRenderer, ContractPdfRenderer>();
        s.AddScoped<IDocumentRenderer, AddendumPdfRenderer>();
        s.AddContractCustomerQueries();
        s.AddDomainEventListener<CustomerSuspended, CustomerSuspendedListener>();
        s.AddScheduledJob<ContractLifecycleJob>();
        s.AddControllers().AddApplicationPart(typeof(ContractModule).Assembly);
        return builder;
    }
}
