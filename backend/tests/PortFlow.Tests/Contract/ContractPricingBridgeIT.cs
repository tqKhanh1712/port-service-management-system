using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NodaTime;
using PortFlow.Contract.Api;
using PortFlow.Contract.Application;
using PortFlow.Pricing.Application;
using PortFlow.Shared.Events;
using PortFlow.Shared.Time;
using PortFlow.Tests.Support;
using PortFlow.Tests.Support.Security;

namespace PortFlow.Tests.Contract;

public sealed class ContractPricingBridgeIT(IntegrationFixture fixture) : IntegrationTest(fixture)
{
    private PortFlowAppFactory app = null!;
    private LocalDate today;
    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        app = Fixture.App; // Child factory retains real F04/F05 modules, replacing only test seams.
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        today = scope.ServiceProvider.GetRequiredService<IBusinessClock>().Today();
        await ExecuteAsync("UPDATE identity.document_type SET requires_esign=false WHERE code='CONTRACT'");
    }
    public override async Task DisposeAsync()
    {
        await ExecuteAsync("UPDATE identity.document_type SET requires_esign=true WHERE code='CONTRACT'");
        await base.DisposeAsync();
    }
    private Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> RealApp() => app.WithWebHostBuilder(b => b.ConfigureServices(s =>
    {
        s.RemoveAll<IPriceChangePreflight>(); s.AddScoped<IPriceChangePreflight, PricingPreflightAdapter>();
        s.RemoveAll<ISubmitRequirementsSource>(); s.AddScoped<ISubmitRequirementsSource, IdentitySubmitRequirementsAdapter>();
    }));
    private static string Iso(LocalDate d) => d.ToString("yyyy-MM-dd", null);
    private async Task<JsonElement> Send(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> host, SeedUser user, string url, object? data, HttpStatusCode expected)
    {
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", TestJwtIssuer.Bearer(user));
        using var response = await client.SendAsync(Json(HttpMethod.Post, url, data is null ? null : JsonSerializer.Serialize(data), Guid.NewGuid().ToString()));
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"{url}: {response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement;
    }
    private async Task Approve(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> host, Guid id, params SeedUser[] users)
    {
        var instance = await ScalarAsync<Guid>("SELECT id FROM workflow.workflow_instance WHERE document_id=@id ORDER BY submitted_at DESC LIMIT 1", new { id });
        foreach (var user in users)
        {
            var step = await ScalarAsync<Guid>("SELECT id FROM workflow.step_instance WHERE instance_id=@instance AND status='PENDING' ORDER BY step_order LIMIT 1", new { instance });
            await Send(host, user, $"/api/v1/workflow-instances/{instance}/steps/{step}/approve", new { }, HttpStatusCode.OK);
        }
    }
    private async Task<Guid> Active(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> host, params string[] codes)
    {
        var customer = await Send(host, SeedUser.SALES01, "/api/v1/customers", new { name="Pricing bridge", taxCode="9"+Random.Shared.NextInt64(100000000,999999999) }, HttpStatusCode.Created);
        var draft = await Send(host, SeedUser.SALES01, "/api/v1/contracts", new {
            customerId=customer.GetProperty("id").GetGuid(), title="Pricing integration", effectiveFrom=Iso(today.PlusDays(-5)), effectiveTo=Iso(today.PlusDays(90)),
            value=new { amount=1000, currency="VND" }, paymentTerms=new { paymentDays=30, method="BANK_TRANSFER" }, serviceTerms="Port services",
            services=(codes.Length==0 ? new[] { "STO-CONT-DAY" } : codes).Select(code=>new {serviceCode=code,mandatory=true}).ToArray()
        }, HttpStatusCode.Created);
        var id=draft.GetProperty("id").GetGuid();
        await Send(host,SeedUser.SALES01,$"/api/v1/contracts/{id}/submit",null,HttpStatusCode.Accepted);
        await Approve(host,id,SeedUser.SALESMGR,SeedUser.LEGAL01,SeedUser.DIRECTOR);
        return id;
    }
    private async Task<Guid> Draft(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> host, Guid contract, LocalDate? date=null)
    {
        var result=await Send(host,SeedUser.SALES01,$"/api/v1/contracts/{contract}/addenda", new {
            type="PRICE_CHANGE",effectiveFrom=Iso(date??today),changes=new { lines=new[] {new {serviceCode="STO-CONT-DAY",unitPrice=80000,currency="VND"}}}
        },HttpStatusCode.Created);
        return result.GetProperty("id").GetGuid();
    }
    [Fact]
    public async Task Real_preflight_approval_dispatch_and_legacy_replay_create_one_price_version()
    {
        await using var host=RealApp(); var contract=await Active(host); var id=await Draft(host,contract);
        await Send(host,SeedUser.SALES01,$"/api/v1/addenda/{id}/submit",null,HttpStatusCode.Accepted);
        await Approve(host,id,SeedUser.SALESMGR,SeedUser.LEGAL01,SeedUser.DIRECTOR);
        for(var i=0;i<100 && await CountAsync("SELECT count(*) FROM pricing.addendum_application WHERE addendum_id=@id",new{id})==0;i++) await Task.Delay(50);
        Assert.Equal("APPLIED",await ScalarAsync<string>("SELECT status FROM pricing.addendum_application WHERE addendum_id=@id",new{id}));
        Assert.Equal(1,await CountAsync("SELECT count(*) FROM pricing.price_list WHERE source_addendum_id=@id",new{id}));
        Assert.Equal(80000m,await ScalarAsync<decimal>("SELECT unit_price FROM pricing.price_list_line WHERE price_list_id IN (SELECT id FROM pricing.price_list WHERE source_addendum_id=@id)",new{id}));
        await using var scope=host.Services.CreateAsyncScope();
        var meta=scope.ServiceProvider.GetRequiredService<EventMetadataFactory>().Create();
        var legacy=new PortFlow.Contract.Api.AddendumEffective(meta,id,contract,today,[new("STO-CONT-DAY",80000,"VND")]);
        await scope.ServiceProvider.GetRequiredService<AddendumPriceChangeListener>().HandleAsync(legacy,default);
        await scope.ServiceProvider.GetRequiredService<IPriceAddendumQuery>().ApplyAsync(id);
        Assert.Equal(1,await CountAsync("SELECT count(*) FROM pricing.price_list WHERE source_addendum_id=@id",new{id}));
    }
    [Theory]
    [InlineData("DRAFT","PRC_VERSION_CONFLICT")]
    [InlineData("EFFECTIVE","PRC_RETROACTIVE_BILLED")]
    public async Task Real_preflight_blocks_conflicts_at_submit(string status,string code)
    {
        await using var host=RealApp();var contract=await Active(host);var id=await Draft(host,contract);
        await Chain(contract,status,today.PlusDays(-2),today);
        var error=await Send(host,SeedUser.SALES01,$"/api/v1/addenda/{id}/submit",null,HttpStatusCode.Conflict);
        Assert.Equal(code,error.GetProperty("errorCode").GetString());
        Assert.Equal("DRAFT",await ScalarAsync<string>("SELECT status FROM contract.addendum WHERE id=@id",new{id}));
    }
    [Fact]
    public async Task Final_approval_rechecks_prices_changed_after_submit()
    {
        await using var host=RealApp();var contract=await Active(host);var id=await Draft(host,contract);
        await Send(host,SeedUser.SALES01,$"/api/v1/addenda/{id}/submit",null,HttpStatusCode.Accepted);
        await Approve(host,id,SeedUser.SALESMGR,SeedUser.LEGAL01);
        await Chain(contract,"EFFECTIVE",today.PlusDays(-2),today);
        var instance=await ScalarAsync<Guid>("SELECT id FROM workflow.workflow_instance WHERE document_id=@id",new{id});
        var step=await ScalarAsync<Guid>("SELECT id FROM workflow.step_instance WHERE instance_id=@instance AND status='PENDING'",new{instance});
        var error=await Send(host,SeedUser.DIRECTOR,$"/api/v1/workflow-instances/{instance}/steps/{step}/approve",new{},HttpStatusCode.Conflict);
        Assert.Equal("PRC_RETROACTIVE_BILLED",error.GetProperty("errorCode").GetString());
        Assert.Equal(0,await CountAsync("SELECT count(*) FROM contract.approved_document WHERE document_id=@id",new{id}));
    }
    [Fact]
    public async Task Legacy_apply_rejects_missing_approved_artifact()
    {
        await using var host=RealApp();var contract=await Active(host);var id=await Draft(host,contract);
        await ExecuteAsync("UPDATE contract.addendum SET status='APPROVED' WHERE id=@id",new{id});
        await using var scope=host.Services.CreateAsyncScope();
        await Assert.ThrowsAsync<PortFlow.Shared.Domain.DomainException>(()=>scope.ServiceProvider.GetRequiredService<IPriceAddendumQuery>().ApplyAsync(id));
        Assert.Equal("APPROVED",await ScalarAsync<string>("SELECT status FROM contract.addendum WHERE id=@id",new{id}));
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Future_apply_revalidates_chain_and_preserves_F04_commit_on_pricing_failure(bool conflict)
    {
        await using var host=RealApp();var contract=await Active(host);var date=today.PlusDays(1);var id=await Draft(host,contract,date);
        await Send(host,SeedUser.SALES01,$"/api/v1/addenda/{id}/submit",null,HttpStatusCode.Accepted);
        await Approve(host,id,SeedUser.SALESMGR,SeedUser.LEGAL01,SeedUser.DIRECTOR);
        Assert.Equal("APPROVED",await ScalarAsync<string>("SELECT status FROM contract.addendum WHERE id=@id",new{id}));
        if(conflict) await Chain(contract,"EFFECTIVE",today.PlusDays(-2),date);
        await using(var scope=host.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IContractLifecycleService>().ApplyAddendumAsync(id,date);
        for(var i=0;i<100 && await CountAsync("SELECT count(*) FROM pricing.addendum_application WHERE addendum_id=@id",new{id})==0;i++) await Task.Delay(50);
        Assert.Equal("APPLIED",await ScalarAsync<string>("SELECT status FROM contract.addendum WHERE id=@id",new{id}));
        Assert.Equal(conflict?"NEEDS_ADJUSTMENT":"APPLIED",await ScalarAsync<string>("SELECT status FROM pricing.addendum_application WHERE addendum_id=@id",new{id}));
        Assert.Equal(conflict?0:1,await CountAsync("SELECT count(*) FROM pricing.price_list WHERE source_addendum_id=@id",new{id}));
        if(conflict) Assert.Equal("PRC_RETROACTIVE_BILLED",await ScalarAsync<string>("SELECT error_code FROM pricing.addendum_application WHERE addendum_id=@id",new{id}));
    }
    [Fact]
    public async Task Multiple_groups_apply_atomically_and_keep_only_contract_services()
    {
        await using var host=RealApp();var contract=await Active(host,"STO-CONT-DAY","TRUCK-TRIP");
        var result=await Send(host,SeedUser.SALES01,$"/api/v1/contracts/{contract}/addenda",new {
            type="PRICE_CHANGE",effectiveFrom=Iso(today),changes=new {lines=new[] {
                new {serviceCode="STO-CONT-DAY",unitPrice=80000,currency="VND"},
                new {serviceCode="TRUCK-TRIP",unitPrice=1000000,currency="VND"}}}
        },HttpStatusCode.Created);
        var id=result.GetProperty("id").GetGuid();
        await Send(host,SeedUser.SALES01,$"/api/v1/addenda/{id}/submit",null,HttpStatusCode.Accepted);
        await Approve(host,id,SeedUser.SALESMGR,SeedUser.LEGAL01,SeedUser.DIRECTOR);
        for(var i=0;i<100 && await CountAsync("SELECT count(*) FROM pricing.addendum_application WHERE addendum_id=@id",new{id})==0;i++) await Task.Delay(50);
        Assert.Equal("APPLIED",await ScalarAsync<string>("SELECT status FROM pricing.addendum_application WHERE addendum_id=@id",new{id}));
        Assert.Equal(2,await CountAsync("SELECT count(*) FROM pricing.price_list WHERE source_addendum_id=@id",new{id}));
        Assert.Equal(2,await CountAsync("SELECT count(*) FROM pricing.price_list_line WHERE price_list_id IN (SELECT id FROM pricing.price_list WHERE source_addendum_id=@id)",new{id}));
    }
    [Fact]
    public async Task Failure_in_later_group_rolls_back_all_generated_price_lists()
    {
        await using var host=RealApp();var contract=await Active(host,"STO-CONT-DAY","TRUCK-TRIP");var date=today.PlusDays(1);
        var result=await Send(host,SeedUser.SALES01,$"/api/v1/contracts/{contract}/addenda",new {
            type="PRICE_CHANGE",effectiveFrom=Iso(date),changes=new {lines=new[] {
                new {serviceCode="STO-CONT-DAY",unitPrice=80000,currency="VND"},
                new {serviceCode="TRUCK-TRIP",unitPrice=1000000,currency="VND"}}}
        },HttpStatusCode.Created);
        var id=result.GetProperty("id").GetGuid();
        await Send(host,SeedUser.SALES01,$"/api/v1/addenda/{id}/submit",null,HttpStatusCode.Accepted);
        await Approve(host,id,SeedUser.SALESMGR,SeedUser.LEGAL01,SeedUser.DIRECTOR);
        // Block the lexically last group after approval so the first group's inserts must roll back.
        await ExecuteAsync("""
            INSERT INTO pricing.price_list(id,code,scope,scope_id,service_type,name,list_version,status,valid_from,valid_to,billed_through,used_in_billing,created_by,owner_department_id)
            SELECT @baseId,@code,'CONTRACT',@contract,g.code,'Billed base',1,'EFFECTIVE',@from,@to,@billed,true,@actor,@dept
            FROM pricing.service s JOIN pricing.service_group g ON g.id=s.group_id
            WHERE s.code IN ('STO-CONT-DAY','TRUCK-TRIP') ORDER BY g.code DESC LIMIT 1
            """,new {baseId=Guid.NewGuid(),code="BR-"+Guid.NewGuid().ToString("N"),contract,from=today.PlusDays(-2).ToDateOnly(),to=today.PlusDays(90).ToDateOnly(),billed=date.ToDateOnly(),actor=SeedUser.ADMIN.Id,dept=SeedUser.DEPT_KD});
        await using(var scope=host.Services.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<IContractLifecycleService>().ApplyAddendumAsync(id,date);
        for(var i=0;i<100 && await CountAsync("SELECT count(*) FROM pricing.addendum_application WHERE addendum_id=@id",new{id})==0;i++) await Task.Delay(50);
        Assert.Equal("NEEDS_ADJUSTMENT",await ScalarAsync<string>("SELECT status FROM pricing.addendum_application WHERE addendum_id=@id",new{id}));
        Assert.Equal(0,await CountAsync("SELECT count(*) FROM pricing.price_list WHERE source_addendum_id=@id",new{id}));
        Assert.Equal(0,await CountAsync("SELECT count(*) FROM pricing.price_list_history WHERE comment LIKE @needle",new{needle="%"+id+"%"}));
    }
    [Fact]
    public async Task Out_of_order_delivery_waits_for_earlier_source_then_retries_without_duplicate_versions()
    {
        // Disable hosted transport only in this child test host to deliver events in a controlled order.
        await using var configured=RealApp();
        await using var host=configured.WithWebHostBuilder(b=>b.ConfigureServices(s=>s.RemoveAll<Microsoft.Extensions.Hosting.IHostedService>()));
        var contract=await Active(host);var first=await Draft(host,contract,today.PlusDays(1));
        await Send(host,SeedUser.SALES01,$"/api/v1/addenda/{first}/submit",null,HttpStatusCode.Accepted);
        await Approve(host,first,SeedUser.SALESMGR,SeedUser.LEGAL01,SeedUser.DIRECTOR);
        var second=await Draft(host,contract,today.PlusDays(2));
        await Send(host,SeedUser.SALES01,$"/api/v1/addenda/{second}/submit",null,HttpStatusCode.Accepted);
        await Approve(host,second,SeedUser.SALESMGR,SeedUser.LEGAL01,SeedUser.DIRECTOR);
        await using(var scope=host.Services.CreateAsyncScope())
        {
            var lifecycle=scope.ServiceProvider.GetRequiredService<IContractLifecycleService>();
            await lifecycle.ApplyAddendumAsync(first,today.PlusDays(2));
            await lifecycle.ApplyAddendumAsync(second,today.PlusDays(2));
        }
        async Task Deliver(Guid id,int offset)
        {
            await using var scope=host.Services.CreateAsyncScope();
            var meta=scope.ServiceProvider.GetRequiredService<EventMetadataFactory>().Create();
            await scope.ServiceProvider.GetRequiredService<AddendumPriceChangeListener>().HandleAsync(
                new(meta,id,contract,today.PlusDays(offset),[new("STO-CONT-DAY",80000,"VND")]),default);
        }
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Deliver(second,2));
        Assert.Equal(0,await CountAsync("SELECT count(*) FROM pricing.addendum_application WHERE addendum_id=@second",new{second}));
        await Deliver(first,1); await Deliver(second,2); await Deliver(second,2);
        Assert.Equal(2,await CountAsync("SELECT count(*) FROM pricing.price_list WHERE scope_id=@contract",new{contract}));
        Assert.Equal(2,await CountAsync("SELECT count(*) FROM pricing.addendum_application WHERE contract_id=@contract AND status='APPLIED'",new{contract}));
    }
    private Task Chain(Guid contract,string status,LocalDate from,LocalDate billed) => ExecuteAsync("""
        INSERT INTO pricing.price_list(id,code,scope,scope_id,service_type,name,list_version,status,valid_from,valid_to,billed_through,used_in_billing,created_by,owner_department_id)
        SELECT @id,@code,'CONTRACT',@contract,g.code,'Bridge base',1,@status,@from,@to,@billed,true,@actor,@dept
        FROM pricing.service s JOIN pricing.service_group g ON g.id=s.group_id WHERE s.code='STO-CONT-DAY'
        """,new {id=Guid.NewGuid(),code="BR-"+Guid.NewGuid().ToString("N"),contract,status,from=from.ToDateOnly(),to=today.PlusDays(90).ToDateOnly(),billed=billed.ToDateOnly(),actor=SeedUser.ADMIN.Id,dept=SeedUser.DEPT_KD});
}
