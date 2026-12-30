using PortFlow.Shared.Audit;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using NSubstitute;
using PortFlow.Contract.Application;
using PortFlow.Contract.Api;
using PortFlow.Customer.Api;
using Microsoft.Extensions.Options;
using PortFlow.ESign.Infrastructure;
using PortFlow.ESign;
using PortFlow.ESign.Api;
using PortFlow.ESign.Application;
using PortFlow.Identity.Api;
using PortFlow.Shared;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Security;

namespace PortFlow.Tests.Contract;

public sealed class ContractSigningBridgeTests
{
    [Fact]
    public async Task Signers_are_active_directors_deduplicated_and_ordered()
    {
        var users = Substitute.For<IUserDirectory>();
        var a = new UserRef(Guid.Parse("00000000-0000-0000-0000-000000000001"), "a", "Director A", null, "a@example.test");
        var b = new UserRef(Guid.Parse("00000000-0000-0000-0000-000000000002"), "b", "Director B", null, "b@example.test");
        users.FindActiveByRoleAsync("DIRECTOR", Arg.Any<CancellationToken>()).Returns(new[] { b, a, b });
        var people = await new ContractSignerResolver(users).ResolveAsync(default);
        Assert.Equal(new[] { a.Id, b.Id }, people.Select(s => s.UserId));
        Assert.Equal(new[] { 1, 2 }, people.Select(s => s.Order));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("invalid-email")]
    public async Task Invalid_signer_configuration_does_not_fall_back_to_another_role(string? email)
    {
        var users = Substitute.For<IUserDirectory>();
        users.FindActiveByRoleAsync("DIRECTOR", Arg.Any<CancellationToken>()).Returns(email is null
            ? Array.Empty<UserRef>() : new[] { new UserRef(Guid.NewGuid(), "x", "Director", null, email) });
        await Assert.ThrowsAsync<DomainException>(() => new ContractSignerResolver(users).ResolveAsync(default));
    }

    [Theory]
    [InlineData("PENDING_SEND", "PendingSend")]
    [InlineData("SENDING", "PendingSend")]
    [InlineData("IN_PROGRESS", "InProgress")]
    [InlineData("PENDING_MANUAL_RETRY", "PendingManualRetry")]
    [InlineData("SIGNED", "Signed")]
    [InlineData("FAILED", "Failed")]
    [InlineData("CANCELLED", "Cancelled")]
    [InlineData("EXPIRED", "Expired")]
    public async Task Adapter_uses_public_session_evidence(string status, string expected)
    {
        var id = Guid.NewGuid();
        var now = Instant.FromUtc(2026, 11, 20, 1, 0);
        var signing = Substitute.For<ISigningService>();
        var view = new SigningSessionView(Guid.NewGuid(), "CONTRACT", id, "simulator", null, status,
            Guid.NewGuid(), new string('a', 64), Guid.NewGuid(), new string('b', 64), 1, now, null, now, now, 1, [],
            [new(1, "WEBHOOK", "done", "IN_PROGRESS", "SIGNED", true, now)]);
        signing.LatestAsync("CONTRACT", id, SystemUser.Instance, Arg.Any<CancellationToken>()).Returns(view);
        using var provider = new ServiceCollection().AddSingleton(signing).BuildServiceProvider();
        var evidence = await new ESignContractSessions(provider).LatestAsync(id, default);
        Assert.NotNull(evidence);
        Assert.Equal(expected, evidence.Phase.ToString());
        Assert.Equal(view.Id, evidence.SessionId);
        Assert.Equal(view.FileSha256, evidence.OriginalHash);
        Assert.Equal(view.SignedFileSha256, evidence.SignedHash);
        Assert.Equal(view.SignedAt, evidence.SignedAt);
    }

    [Fact]
    public async Task Missing_service_or_wrong_document_is_not_successful_evidence()
    {
        using var missing = new ServiceCollection().BuildServiceProvider();
        await Assert.ThrowsAsync<DomainException>(() => new ESignContractSessions(missing).LatestAsync(Guid.NewGuid(), default));
        var signing = Substitute.For<ISigningService>();
        signing.LatestAsync("CONTRACT", Arg.Any<Guid>(), SystemUser.Instance, Arg.Any<CancellationToken>())
            .Returns(new SigningSessionView(Guid.NewGuid(), "PAYMENT_SHEET", Guid.NewGuid(), "simulator", null, "SIGNED",
                Guid.NewGuid(), "a", null, null, 0, Instant.MinValue, null, Instant.MaxValue, Instant.MinValue, 0, [], []));
        using var wrong = new ServiceCollection().AddSingleton(signing).BuildServiceProvider();
        await Assert.ThrowsAsync<DomainException>(() => new ESignContractSessions(wrong).LatestAsync(Guid.NewGuid(), default));
    }

    [Fact]
    public async Task Actual_F08_registry_resolves_Contract_without_a_constructor_cycle()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "test" });
        builder.Configuration["Portflow:ESign:DocumentTypes:0"] = "CONTRACT";
        builder.AddPortFlowShared();
        builder.Services.AddSingleton(Substitute.For<IAuditAppender>());
        builder.AddPortFlowESign();
        PortFlow.Contract.ContractModule.AddPortFlowContract(builder);
        builder.Services.AddSingleton(Substitute.For<ICustomerQuery>());
        builder.Services.AddSingleton(Substitute.For<IContractServiceCatalog>());
        builder.Services.AddSingleton(Substitute.For<IDataScopeQuery>());
        builder.Services.AddSingleton(Substitute.For<IUserDirectory>());
        await using var provider = builder.Services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var registry = scope.ServiceProvider.GetRequiredService<SigningHandlers>();
        registry.Validate(scope.ServiceProvider.GetRequiredService<IOptions<SigningOptions>>().Value.DocumentTypes);
        Assert.IsType<ContractSigningHandler>(registry.Get("CONTRACT"));
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<ISigningService>());
    }
}
