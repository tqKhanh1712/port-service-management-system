using PortFlow.Shared.Audit;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using PortFlow.Contract;
using PortFlow.Contract.Api;
using PortFlow.Contract.Application;
using PortFlow.Contract.Infrastructure;
using PortFlow.Customer.Api;
using PortFlow.ESign.Api;
using PortFlow.Identity.Api;
using PortFlow.Shared;
using PortFlow.Shared.Attachment;
using PortFlow.Shared.Security;
using PortFlow.Workflow.Api;

namespace PortFlow.Tests.Contract;

public sealed class ContractModuleIntegrationTests
{
    [Fact]
    public async Task Module_resolves_full_contract_graph_with_public_dependency_stubs()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "test" });
        builder.AddPortFlowShared();
        builder.Services.AddSingleton(Substitute.For<IAuditAppender>());
        // Match the legacy Host call before AddPortFlowContract: it must not register a second IContractQuery.
        builder.Services.AddContractCustomerQueries();
        builder.AddPortFlowContract();
        builder.Services.AddScoped(_ => Substitute.For<ICustomerQuery>());
        builder.Services.AddScoped(_ => Substitute.For<IContractServiceCatalog>());
        builder.Services.AddScoped(_ => Substitute.For<IDataScopeQuery>());
        builder.Services.AddScoped(_ => Substitute.For<IUserDirectory>());
        builder.Services.AddScoped(_ => Substitute.For<IDocumentTypeQuery>());
        builder.Services.AddScoped(_ => Substitute.For<IWorkflowService>());
        builder.Services.AddScoped(_ => Substitute.For<ICurrentUserProvider>());

        await using var provider = builder.Services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var services = scope.ServiceProvider;
        Assert.IsType<ContractQueryService>(Assert.Single(services.GetServices<IContractQuery>()));
        Assert.NotNull(services.GetRequiredService<ContractCommandService>());
        Assert.NotNull(services.GetRequiredService<AddendumCommandService>());
        Assert.NotNull(services.GetRequiredService<IContractLifecycleService>());
        Assert.NotNull(services.GetRequiredService<ContractViewService>());
        Assert.NotNull(services.GetRequiredService<ContractDocumentService>());
        Assert.NotNull(services.GetRequiredService<IPriceAddendumQuery>());
        Assert.Contains(services.GetServices<IApprovableDocumentHandler>(), h => h.DocumentType == "CONTRACT");
        Assert.Contains(services.GetServices<IApprovableDocumentHandler>(), h => h.DocumentType == "ADDENDUM");
        Assert.Contains(services.GetServices<IAttachmentAccessPolicy>(), p => p.EntityType == "CONTRACT");
        Assert.Contains(services.GetServices<IAttachmentAccessPolicy>(), p => p.EntityType == "ADDENDUM");
        Assert.Contains(services.GetServices<IDocumentRenderer>(), r => r.DocumentType == "CONTRACT");
        Assert.Contains(services.GetServices<IDocumentRenderer>(), r => r.DocumentType == "ADDENDUM");
    }
}
