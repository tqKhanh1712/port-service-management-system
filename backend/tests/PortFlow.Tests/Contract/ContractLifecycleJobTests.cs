using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

using NodaTime;

using NSubstitute;

using PortFlow.Contract.Api;
using PortFlow.Contract.Infrastructure;
using PortFlow.Shared.Time;
namespace PortFlow.Tests.Contract;

public sealed class ContractLifecycleJobTests
{
    [Fact]
    public async Task MoreThanOneBatchIsDrainedAndFailedHeadDoesNotStarveOtherItems()
    {
        IBusinessClock clock = new ContractTestClock(); var today = clock.Today();
        var blocked = Guid.NewGuid(); var remaining = new List<Guid> { blocked }; remaining.AddRange(Enumerable.Range(0, 205).Select(_ => Guid.NewGuid()));
        var service = Substitute.For<IContractLifecycleService>();
        service.FindDueAddendaAsync(today, Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(call => Task.FromResult<IReadOnlyList<Guid>>(remaining.Take(call.Arg<int>()).ToList()));
        service.FindDueForActivationAsync(today, Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<Guid>>([]));
        service.FindDueForExpiryAsync(today, Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<Guid>>([]));
        service.ApplyAddendumAsync(Arg.Any<Guid>(), today, Arg.Any<CancellationToken>()).Returns(call =>
        { var id = call.Arg<Guid>(); if (id == blocked) return Task.FromException(new InvalidOperationException("Persistently failed item")); remaining.Remove(id); return Task.CompletedTask; });
        using var provider = new ServiceCollection().AddSingleton(service).BuildServiceProvider();
        var job = new ContractLifecycleJob(provider.GetRequiredService<IServiceScopeFactory>(), clock, new ConfigurationBuilder().Build(), NullLogger<ContractLifecycleJob>.Instance);
        await job.RunAsync(default);
        Assert.Equal(new[] { blocked }, remaining);
        await service.Received(1).ApplyAddendumAsync(blocked, today, Arg.Any<CancellationToken>());
        await service.Received(206).ApplyAddendumAsync(Arg.Any<Guid>(), today, Arg.Any<CancellationToken>());
    }
}