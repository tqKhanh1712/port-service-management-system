using System.Net;

using Microsoft.Extensions.DependencyInjection;

using NodaTime;

using PortFlow.Contract.Api;
using PortFlow.Contract.Application;
using PortFlow.Contract.Infrastructure;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Time;
using PortFlow.Tests.Support.Security;
namespace PortFlow.Tests.Contract;

public sealed partial class ContractFlowIT
{
    [Fact]
    public async Task ActivePeriodsPreserveExtensionGapAndHistoryAfterCancellation()
    {
        var start = Today; var parent = await Active(await Customer(), Today.PlusDays(2));
        await using (var scope = Fixture.App.Services.CreateAsyncScope()) Assert.Null(await scope.ServiceProvider.GetRequiredService<IContractQuery>().GetActiveAtAsync(parent, start.PlusDays(-1)));
        ((ContractTestClock)Fixture.App.Services.GetRequiredService<IBusinessClock>()).OffsetDays = 5; Today = start.PlusDays(5);
        await using (var scope = Fixture.App.Services.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<IContractLifecycleService>().ExpireAsync(parent, Today);
        var a = await Addendum(parent, "EXTENSION", Today, new { newEffectiveTo = Iso(Today.PlusDays(60)) }); await SubmitAddendum(a); await Approve("ADDENDUM", a, SeedUser.SALESMGR, SeedUser.DIRECTOR);
        await using (var scope = Fixture.App.Services.CreateAsyncScope())
        {
            var q = scope.ServiceProvider.GetRequiredService<IContractQuery>(); Assert.NotNull(await q.GetActiveAtAsync(parent, start)); Assert.Null(await q.GetActiveAtAsync(parent, start.PlusDays(3))); Assert.NotNull(await q.GetActiveAtAsync(parent, Today));
            Assert.False(await q.IsActiveThroughoutAsync(parent, new(start, Today)));
        }
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM contract.contract_active_period WHERE contract_id=@parent", new { parent }));
        await Expect(await Send(SeedUser.SALESMGR, HttpMethod.Post, $"/api/v1/contracts/{parent}/cancel", "{\"reason\":\"Cancel extended contract\"}"), HttpStatusCode.OK);
        await using (var scope = Fixture.App.Services.CreateAsyncScope())
        { var q = scope.ServiceProvider.GetRequiredService<IContractQuery>(); Assert.NotNull(await q.GetActiveAtAsync(parent, Today)); Assert.Null(await q.GetActiveAtAsync(parent, Today.PlusDays(1))); Assert.Null(await q.GetActiveAtAsync(parent, start.PlusDays(3))); }
    }
    [Fact]
    public async Task ConcurrentApplyCommitsOneCheckpointAndOneEvent()
    {
        var parent = await Active(await Customer()); var a = await Addendum(parent, "PAYMENT_TERMS", Today.PlusDays(1), new { paymentDays = 45, method = "BANK_TRANSFER" });
        await SubmitAddendum(a); await Approve("ADDENDUM", a, SeedUser.SALESMGR, SeedUser.LEGAL01, SeedUser.DIRECTOR);
        async Task Apply() { await using var scope = Fixture.App.Services.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<IContractLifecycleService>().ApplyAddendumAsync(a, Today.PlusDays(1)); }
        await Task.WhenAll(Apply(), Apply());
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM contract.contract_terms WHERE source_addendum_id=@a", new { a }));
        Assert.Equal(1, await CountAsync("SELECT count(DISTINCT serialized_event) FROM shared.event_publication WHERE event_type LIKE '%AddendumEffective,%' AND serialized_event LIKE @id", new { id = "%" + a + "%" }));
    }
    [Fact]
    public async Task CancellationDoesNotWaitInReverseLockOrderAndRollsBackWorkflowChanges()
    {
        var parent = await Active(await Customer()); var a = await Addendum(parent, "PAYMENT_TERMS", Today.PlusDays(1), new { paymentDays = 45, method = "BANK_TRANSFER" }); await SubmitAddendum(a);
        var locked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task Hold() { await using var scope = Fixture.App.Services.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<ITransactionRunner>().ExecuteAsync(async ct => { await scope.ServiceProvider.GetRequiredService<ContractAccess>().AddendumForUpdateAsync(null, a, ct); locked.SetResult(); await release.Task; }); }
        var holder = Hold(); await locked.Task.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            var response = await Send(SeedUser.SALESMGR, HttpMethod.Post, $"/api/v1/contracts/{parent}/cancel", "{\"reason\":\"Cancel during concurrent operation\"}").WaitAsync(TimeSpan.FromSeconds(10)); await Expect(response, HttpStatusCode.Conflict);
            Assert.Equal("RUNNING", await ScalarAsync<string>("SELECT status FROM workflow.workflow_instance WHERE document_id=@a", new { a })); Assert.Equal("ACTIVE", (await Get(parent)).GetProperty("status").GetString());
        }
        finally { release.SetResult(); await holder; }
        await Expect(await Send(SeedUser.SALESMGR, HttpMethod.Post, $"/api/v1/contracts/{parent}/cancel", "{\"reason\":\"Retry after lock release\"}"), HttpStatusCode.OK);
    }
    [Fact]
    public async Task ExtensionWindowRecheckedAtApprovalButNotAtCatchUp()
    {
        var parent = await Active(await Customer(), Today.PlusDays(1)); var a = await Addendum(parent, "EXTENSION", Today.PlusDays(1), new { newEffectiveTo = Iso(Today.PlusDays(365)) }); await SubmitAddendum(a); await Approve("ADDENDUM", a, SeedUser.SALESMGR);
        var clock = (ContractTestClock)Fixture.App.Services.GetRequiredService<IBusinessClock>(); clock.OffsetDays = 32; await FinalApprovalFails(a, HttpStatusCode.Conflict);
        clock.OffsetDays = 0; await Approve("ADDENDUM", a, SeedUser.DIRECTOR); clock.OffsetDays = 40;
        await using var scope = Fixture.App.Services.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<IContractLifecycleService>().ApplyAddendumAsync(a, Today.PlusDays(40));
        Assert.Equal("APPLIED", await ScalarAsync<string>("SELECT status FROM contract.addendum WHERE id=@a", new { a }));
    }
    [Fact]
    public async Task LegacyTermsMissingSequenceFailWithoutGuessingHistory()
    {
        var parent = await Active(await Customer()); await ExecuteAsync("UPDATE contract.contract_terms SET apply_sequence=NULL WHERE contract_id=@parent", new { parent });
        await Expect(await Send(SeedUser.SALES01, HttpMethod.Get, $"/api/v1/contracts/{parent}/terms"), HttpStatusCode.Conflict);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, (await Get(parent)).GetProperty("currentTerms").ValueKind);
    }
    [Fact]
    public async Task ReminderRangeExcludesDayZeroAndUsesVerifiedActivePeriods()
    {
        var id = await Active(await Customer(), Today.PlusDays(5)); var todayEnd = await Active(await Customer(), Today);
        await using var scope = Fixture.App.Services.CreateAsyncScope(); var rows = await scope.ServiceProvider.GetRequiredService<ContractReadRepository>().ExpiringWithinAsync(Today, 30, default);
        Assert.Contains(rows, r => r.ContractId == id && r.DaysLeft == 5); Assert.DoesNotContain(rows, r => r.ContractId == todayEnd);
    }
    [Fact]
    public async Task LockRefreshesServicesAsWellAsStatusWithoutReplacingAggregateReference()
    {
        var id = await Active(await Customer()); await using var scope = Fixture.App.Services.CreateAsyncScope();
        var access = scope.ServiceProvider.GetRequiredService<ContractAccess>(); var before = await access.ContractAsync(null, id);
        Assert.DoesNotContain(before.Services, s => s.ServiceCode == "REEFER_PLUGIN");
        var a = await Addendum(id, "SERVICE_ADDITION", Today, new { services = new[] { new { serviceCode = "REEFER_PLUGIN", mandatory = false } } }); await SubmitAddendum(a); await Approve("ADDENDUM", a, SeedUser.SALESMGR, SeedUser.LEGAL01, SeedUser.DIRECTOR);
        await scope.ServiceProvider.GetRequiredService<ITransactionRunner>().ExecuteAsync(async ct =>
        { var refreshed = await access.ContractForUpdateAsync(null, id, ct); Assert.Same(before, refreshed); Assert.Contains(refreshed.Services, s => s.ServiceCode == "REEFER_PLUGIN"); });
    }

    [Fact]
    public async Task MissingLegacyApprovalEvidenceIsAnErrorRatherThanEmptyServiceList()
    {
        var id = await Active(await Customer());
        await ExecuteAsync("UPDATE contract.contract SET approved_at=NULL WHERE id=@id", new { id });
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        var error = await Assert.ThrowsAsync<DomainException>(() => scope.ServiceProvider.GetRequiredService<IContractQuery>().GetServicesAtAsync(id, Today));
        Assert.Equal("CTR_INVALID_STATE", error.Code.Code);
    }

}