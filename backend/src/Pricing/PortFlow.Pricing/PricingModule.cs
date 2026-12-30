using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

using PortFlow.Contract.Api;
using PortFlow.Identity.Api;
using PortFlow.Pricing.Api;
using PortFlow.Pricing.Application;
using PortFlow.Pricing.Domain;
using PortFlow.Pricing.Infrastructure;
using PortFlow.Pricing.Web;
using PortFlow.Shared.Outbox;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Scheduling;
using PortFlow.Workflow.Api;
using PortFlow.Workflow.Api.Events;

namespace PortFlow.Pricing;

public static class PricingModule
{
    public static WebApplicationBuilder AddPortFlowPricing(this WebApplicationBuilder builder)
    {
        var services = builder.Services;
        services.AddSingleton(new PricingOptions());
        services.AddSingleton<PricingResolver>();
        services.AddSingleton<IConstraintErrorMapping, PricingConstraintErrorMapping>();
        services.AddScoped<PricingStore>();
        services.AddScoped<CatalogService>();
        services.AddScoped<PriceListService>();
        services.AddScoped<PricingResolverService>();
        services.AddScoped<PricingApproval>();
        services.AddScoped<PricingNotifications>();
        services.AddScoped<PriceListExpiryRecipients>();
        services.AddScoped<PricingSnapshotService>();
        services.AddScoped<IServiceCatalogQuery>(sp => sp.GetRequiredService<CatalogService>());
        services.AddScoped<IServiceReferenceRegistry>(sp => sp.GetRequiredService<CatalogService>());
        services.AddScoped<IContractServiceCatalog, ContractServiceCatalogAdapter>();
        services.AddScoped<IContractPriceChangeGuard, ContractPriceChangeGuard>();
        services.AddScoped<IPricingResolver>(sp => sp.GetRequiredService<PricingResolverService>());
        services.AddScoped<IPriceListReadApi>(sp => sp.GetRequiredService<PriceListService>());
        services.AddScoped<IPriceListLifecycleApi>(sp => sp.GetRequiredService<PricingApproval>());
        services.AddScoped<IPricingSnapshotService>(sp => sp.GetRequiredService<PricingSnapshotService>());
        services.AddScoped<IApprovableDocumentHandler>(sp => sp.GetRequiredService<PricingApproval>());
        services.AddScoped<IScopeResolver, PricingScopeResolver>();
        services.AddScheduledJob<PriceListLifecycleJob>();
        services.AddScheduledJob<PriceListExpiryReminderJob>();
        services.AddDomainEventListener<IPriceListEvent, PricingNotifications>();
        services.AddDomainEventListener<StepAssigned, PricingStepNotifications>();
        services.AddDomainEventListener<RevisionRequested, PricingRevisionNotifications>();
        services.AddDomainEventListener<DocumentApproved, PricingApprovedNotifications>();
        services.AddDomainEventListener<AddendumEffective, AddendumPriceChangeListener>();
        services.AddDomainEventListener<PortFlow.Contract.Api.Events.AddendumEffective, ContractAddendumPriceChangeListener>();
        services.AddControllers().AddApplicationPart(typeof(CatalogController).Assembly);
        return builder;
    }
}

internal sealed class PricingScopeResolver(PricingStore db) : IScopeResolver
{
    public string ResourceType => "PRICE_LIST";

    public Task<Guid?> OwnerDepartmentOfAsync(Guid id, CancellationToken ct) =>
        db.QuerySingleOrDefaultAsync<Guid?>(
            "SELECT owner_department_id FROM pricing.price_list WHERE id = @id",
            new { id },
            ct);
}
