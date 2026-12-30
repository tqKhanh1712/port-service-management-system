using System.Net;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using PortFlow.Contract.Application;
using PortFlow.Contract.Infrastructure;
using PortFlow.ESign.Api;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Events;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Security;
using PortFlow.Shared.Time;
using PortFlow.Tests.Support.Security;
namespace PortFlow.Tests.Contract;

public sealed partial class ContractFlowIT
{
    [Fact]
    public async Task ContractSigningOutcomesNotifySubmitterOncePerEvent()
    {
        var id = await Create(await Customer());
        await Submit(id);
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var tx = sp.GetRequiredService<ITransactionRunner>();
        var publisher = sp.GetRequiredService<DomainEventPublisher>();
        var metadata = sp.GetRequiredService<EventMetadataFactory>();
        var failed = new SigningFailed(metadata.Create(SystemUser.Instance), Guid.NewGuid(), "CONTRACT", id, "Demo failure");
        var signed = new SigningCompleted(metadata.Create(SystemUser.Instance), Guid.NewGuid(), "CONTRACT", id, Guid.NewGuid(), new string('a', 64));
        await tx.ExecuteAsync(async ct =>
        {
            await publisher.PublishAsync(failed, ct);
            await publisher.PublishAsync(failed, ct);
            await publisher.PublishAsync(signed, ct);
        });

        Task<long> Count() => CountAsync("""
            SELECT count(*) FROM notification.notification
            WHERE recipient_user_id=@recipient AND link=@link AND source_event_id IN (@failed,@signed)
            """, new { recipient = SeedUser.SALES01.Id, link = $"/contracts/{id:D}", failed = failed.Metadata.EventId, signed = signed.Metadata.EventId });
        for (var attempt = 0; attempt < 100 && await Count() != 2; attempt++)
            await Task.Delay(100);
        Assert.Equal(2, await Count());
    }

    private sealed class SigningSessions : IContractSigningSessions
    {
        internal SigningEvidence? Current { get; set; }
        public Task<SigningEvidence?> LatestAsync(Guid id, CancellationToken ct) => Task.FromResult(Current);
    }
    [Theory]
    [InlineData("onTime")]
    [InlineData("late")]
    [InlineData("cancelled")]
    public async Task SigningBindsOriginalRevisionAcceptsDifferentSignedHashAndNeverResurrects(string completion)
    {
        await ExecuteAsync("UPDATE identity.document_type SET requires_esign=true WHERE code='CONTRACT'");
        var id = await Create(await Customer(), to: Today.PlusDays(2)); await Submit(id); await Approve("CONTRACT", id, SeedUser.SALESMGR, SeedUser.LEGAL01, SeedUser.DIRECTOR);
        var original = await Pdf("CONTRACT", id); var session = Guid.NewGuid(); var file = Guid.NewGuid(); var source = new SigningSessions { Current = new(session, SigningPhase.InProgress, original.Sha256) };
        await using (var scope = Fixture.App.Services.CreateAsyncScope())
        { var service = ActivatorUtilities.CreateInstance<ContractSigningLifecycle>(scope.ServiceProvider, (object)new IContractSigningSessions[] { source }); await service.StartedAsync(id, session); await service.StartedAsync(id, session); }
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM contract.document_signing_binding WHERE session_id=@session", new { session }));
        if (completion == "late") ((ContractTestClock)Fixture.App.Services.GetRequiredService<IBusinessClock>()).OffsetDays = 3;
        if (completion == "cancelled") await Expect(await Send(SeedUser.SALESMGR, HttpMethod.Post, $"/api/v1/contracts/{id}/cancel", "{\"reason\":\"Cancel before signing result\"}"), HttpStatusCode.OK);
        var clock = Fixture.App.Services.GetRequiredService<IBusinessClock>(); source.Current = new(session, SigningPhase.Signed, original.Sha256, new string('a', 64), file, clock.Now());
        await using (var scope = Fixture.App.Services.CreateAsyncScope())
        { var service = ActivatorUtilities.CreateInstance<ContractSigningLifecycle>(scope.ServiceProvider, (object)new IContractSigningSessions[] { source }); await service.SignedAsync(id, new string('a', 64), file); await service.SignedAsync(id, new string('a', 64), file); }
        Assert.Equal(completion == "onTime" ? "ACTIVE" : completion == "late" ? "APPROVED" : "CANCELLED", (await Get(id)).GetProperty("status").GetString());
        Assert.Equal(original.Content, (await Pdf("CONTRACT", id)).Content);
        Assert.Equal(completion == "onTime" ? 1 : 0, await CountAsync("SELECT count(*) FROM contract.contract_active_period WHERE contract_id=@id", new { id }));
    }
    [Fact]
    public async Task OldSessionFailureAndWrongOriginalCannotOverwriteRetry()
    {
        await ExecuteAsync("UPDATE identity.document_type SET requires_esign=true WHERE code='CONTRACT'"); var id = await Create(await Customer()); await Submit(id); await Approve("CONTRACT", id, SeedUser.SALESMGR, SeedUser.LEGAL01, SeedUser.DIRECTOR);
        var original = await Pdf("CONTRACT", id); var first = Guid.NewGuid(); var second = Guid.NewGuid(); var source = new SigningSessions { Current = new(first, SigningPhase.InProgress, original.Sha256) };
        await using var scope = Fixture.App.Services.CreateAsyncScope(); var service = ActivatorUtilities.CreateInstance<ContractSigningLifecycle>(scope.ServiceProvider, (object)new IContractSigningSessions[] { source });
        await service.StartedAsync(id, first); source.Current = new(first, SigningPhase.Failed, original.Sha256); await service.FailedAsync(id, first);
        source.Current = new(second, SigningPhase.InProgress, new string('b', 64)); await Assert.ThrowsAsync<DomainException>(() => service.StartedAsync(id, second));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM contract.document_signing_binding WHERE session_id=@second", new { second }));
        source.Current = new(second, SigningPhase.InProgress, original.Sha256); await service.StartedAsync(id, second); await service.FailedAsync(id, first);
        Assert.Equal("IN_PROGRESS", (await Get(id)).GetProperty("signingState").GetString());
    }
    [Fact]
    public async Task MissingSigningSourceCannotPretendSigningStarted()
    {
        await ExecuteAsync("UPDATE identity.document_type SET requires_esign=true WHERE code='CONTRACT'"); var id = await Create(await Customer()); await Submit(id); await Approve("CONTRACT", id, SeedUser.SALESMGR, SeedUser.LEGAL01, SeedUser.DIRECTOR);
        await using var scope = Fixture.App.Services.CreateAsyncScope(); await Assert.ThrowsAsync<DomainException>(() => scope.ServiceProvider.GetRequiredService<ContractSigningLifecycle>().StartedAsync(id, Guid.NewGuid()));
        Assert.Equal("PENDING", (await Get(id)).GetProperty("signingState").GetString());
    }
    [Fact]
    public async Task MissingSubmitConfigurationAdapterCannotAssumeDefaultRules()
    {
        var id = await Create(await Customer()); using var app = Fixture.App.WithWebHostBuilder(b => b.ConfigureServices(s => s.RemoveAll<ISubmitRequirementsSource>())); using var client = app.CreateClient(); client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", TestJwtIssuer.Bearer(SeedUser.SALES01));
        var detail = await Expect(await client.GetAsync($"/api/v1/contracts/{id}"), HttpStatusCode.OK);
        Assert.DoesNotContain(detail.GetProperty("allowedActions").EnumerateArray(), a => a.GetString() == "SUBMIT");
        await Expect(await client.SendAsync(Json(HttpMethod.Post, $"/api/v1/contracts/{id}/submit", null, Guid.NewGuid().ToString())), HttpStatusCode.Conflict);
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM workflow.workflow_instance WHERE document_id=@id", new { id })); Assert.Equal(0, await ScalarAsync<int>("SELECT revision FROM contract.contract WHERE id=@id", new { id }));
    }
}
