using NodaTime;

using PortFlow.Contract.Application;
using PortFlow.Contract.Domain;
namespace PortFlow.Tests.Contract;

internal sealed class TestPriceChangePreflight : IPriceChangePreflight
{
    public Task ValidateAsync(Guid contractId, Guid? addendumId, PriceChange changes, LocalDate effectiveFrom, CancellationToken ct) => Task.CompletedTask;
}

// Explicit F01 response "no override", only in the isolated test host.
internal sealed class TestSubmitRequirementsSource : ISubmitRequirementsSource
{
    public Task<SubmitRequirements?> OverrideAsync(string documentType, CancellationToken ct) => Task.FromResult<SubmitRequirements?>(null);
}