using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PortFlow.Contract.Application;

namespace PortFlow.Tests.Contract;

/// <summary>Test/browser harness uses the real F01 requirements adapter; never register a fake production dependency.</summary>
public static class CustomerContractTestHost
{
    public static void UseRealRequirements(IServiceCollection services)
    {
        services.RemoveAll<ISubmitRequirementsSource>();
        services.AddScoped<ISubmitRequirementsSource, IdentitySubmitRequirementsAdapter>();
    }
}
