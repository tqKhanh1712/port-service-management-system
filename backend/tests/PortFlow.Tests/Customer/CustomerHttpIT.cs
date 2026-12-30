using System.Net;
using System.Text.Json;

using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using PortFlow.Contract.Application;
using PortFlow.Tests.Support;
using PortFlow.Tests.Support.Security;

namespace PortFlow.Tests.Customer;

public sealed class CustomerHttpIT(IntegrationFixture fixture) : IntegrationTest(fixture)
{
    private static string Tax() => "9" + Random.Shared.NextInt64(100000000, 999999999).ToString();
    private async Task<JsonElement> Create(string? tax = null)
    {
        var payload = JsonSerializer.Serialize(new { name = "Integration customer", taxCode = tax ?? Tax(), contacts = Array.Empty<object>() });
        var response = await Http.SendAsync(Json(HttpMethod.Post, "/api/v1/customers", payload, Guid.NewGuid().ToString()));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode); return await ReadJsonAsync(response);
    }
    [Fact]
    public async Task CustomerCreateUpdateStatusAndScopeUseRealDatabase()
    {
        Http = ClientAs(SeedUser.SALES01);
        var created = await Create(); var id = created.GetProperty("id").GetGuid();
        Assert.Equal("ACTIVE", created.GetProperty("status").GetString());
        var get = await Http.GetAsync($"/api/v1/customers/{id}"); Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        var request = Json(HttpMethod.Put, $"/api/v1/customers/{id}", """{"name":"Updated name","contacts":[]} """); request.Headers.Add("If-Match", "\"0\"");
        var updated = await Http.SendAsync(request); Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal(1, (await ReadJsonAsync(updated)).GetProperty("version").GetInt64());
        var stale = Json(HttpMethod.Put, $"/api/v1/customers/{id}", """{"name":"stale"}"""); stale.Headers.Add("If-Match", "\"0\"");
        Assert.Equal(HttpStatusCode.Conflict, (await Http.SendAsync(stale)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Http.SendAsync(Json(HttpMethod.Post, $"/api/v1/customers/{id}/suspend", """{"reason":"Valid suspension reason"}""", Guid.NewGuid().ToString()))).StatusCode);
        using var manager = ClientAs(SeedUser.SALESMGR);
        Assert.Equal(HttpStatusCode.OK, (await manager.SendAsync(Json(HttpMethod.Post, $"/api/v1/customers/{id}/suspend", """{"reason":"Valid suspension reason"}""", Guid.NewGuid().ToString()))).StatusCode);
        Assert.Equal("SUSPENDED", (await ReadJsonAsync(await Http.GetAsync($"/api/v1/customers/{id}"))).GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.OK, (await manager.SendAsync(Json(HttpMethod.Post, $"/api/v1/customers/{id}/reactivate", """{"reason":"Resume service"}""", Guid.NewGuid().ToString()))).StatusCode);
        await ExecuteAsync("UPDATE customer.customer SET owner_department_id=@dept WHERE id=@id", new { dept = SeedUser.DEPT_KT, id });
        Assert.Equal(HttpStatusCode.NotFound, (await Http.GetAsync($"/api/v1/customers/{id}")).StatusCode);
    }
    [Fact]
    public async Task ValidationDuplicateTaxAndIdempotencyAreEnforced()
    {
        Http = ClientAs(SeedUser.SALES01); var tax = Tax(); var key = Guid.NewGuid().ToString(); var payload = JsonSerializer.Serialize(new { name = "Replay customer", taxCode = tax });
        var first = await Http.SendAsync(Json(HttpMethod.Post, "/api/v1/customers", payload, key));
        var replay = await Http.SendAsync(Json(HttpMethod.Post, "/api/v1/customers", payload, key));
        Assert.Equal(HttpStatusCode.Created, first.StatusCode); Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.Equal((await ReadJsonAsync(first)).GetProperty("id").GetGuid(), (await ReadJsonAsync(replay)).GetProperty("id").GetGuid());
        var duplicate = await Http.SendAsync(Json(HttpMethod.Post, "/api/v1/customers", payload, Guid.NewGuid().ToString()));
        Assert.Equal("CUS_TAX_CODE_DUPLICATE", await ErrorCodeAsync(duplicate));
        var invalid = await Http.SendAsync(Json(HttpMethod.Post, "/api/v1/customers", """{"name":"Invalid tax","taxCode":"abc"}""", Guid.NewGuid().ToString()));
        Assert.Equal("CUS_TAX_CODE_INVALID", await ErrorCodeAsync(invalid));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Anonymous.GetAsync("/api/v1/customers")).StatusCode);
    }
    [Fact]
    public async Task CatalogCustomerOverviewAndContractSubmitWorkWithoutFakeConfigAdapter()
    {
        using var app = Fixture.App.WithWebHostBuilder(b => b.ConfigureServices(s => { s.RemoveAll<ISubmitRequirementsSource>(); s.AddScoped<ISubmitRequirementsSource, IdentitySubmitRequirementsAdapter>(); }));
        using var client = app.CreateClient(); client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", TestJwtIssuer.Bearer(SeedUser.SALES01));
        Http = ClientAs(SeedUser.SALES01); var customer = await Create(); var id = customer.GetProperty("id").GetGuid();
        var services = await client.GetAsync("/api/v1/services?active=true"); Assert.Equal(HttpStatusCode.OK, services.StatusCode);
        var code = (await ReadJsonAsync(services))[0].GetProperty("code").GetString();
        Assert.True((await ReadJsonAsync(await client.GetAsync("/api/v1/service-groups"))).GetArrayLength() > 0);
        var draft = JsonSerializer.Serialize(new { customerId = id, title = "Real config contract", effectiveFrom = "2026-11-01", effectiveTo = "2027-12-31", value = new { amount = 1000, currency = "VND" }, paymentTerms = new { paymentDays = 30, method = "BANK_TRANSFER" }, serviceTerms = "Service terms", services = new[] { new { serviceCode = code, mandatory = false } } });
        var created = await client.SendAsync(Json(HttpMethod.Post, "/api/v1/contracts", draft, Guid.NewGuid().ToString())); Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var contractId = (await ReadJsonAsync(created)).GetProperty("id").GetGuid();
        var submit = await client.SendAsync(Json(HttpMethod.Post, $"/api/v1/contracts/{contractId}/submit", null, Guid.NewGuid().ToString()));
        Assert.Equal(HttpStatusCode.Accepted, submit.StatusCode);
        var overview = await ReadJsonAsync(await client.GetAsync($"/api/v1/customers/{id}/overview"));
        Assert.Equal(1, overview.GetProperty("contracts").GetProperty("total").GetInt64());
    }
    [Fact]
    public async Task RealRequirementsQueryRejectsMalformedConfigAndHonoursAttachmentOverride()
    {
        var saved = await ScalarAsync<string>("SELECT submit_requirements::text FROM identity.document_type WHERE code='CONTRACT'");
        try
        {
            await ExecuteAsync("UPDATE identity.document_type SET submit_requirements='{}'::jsonb WHERE code='CONTRACT'");
            await using var scope = Fixture.App.Services.CreateAsyncScope();
            var query = scope.ServiceProvider.GetRequiredService<PortFlow.Identity.Api.IDocumentSubmitRequirementsQuery>();
            Assert.Null(await query.GetOverrideAsync("CONTRACT"));
            await ExecuteAsync("UPDATE identity.document_type SET submit_requirements=@json::jsonb WHERE code='CONTRACT'", new { json = "{\"requireAttachment\":true,\"requiredFields\":[\"title\"]}" });
            await using var configured = Fixture.App.Services.CreateAsyncScope();
            var value = await configured.ServiceProvider.GetRequiredService<PortFlow.Identity.Api.IDocumentSubmitRequirementsQuery>().GetOverrideAsync("CONTRACT"); Assert.True(value!.RequireAttachment); Assert.Contains("title", value.RequiredFields);
            await ExecuteAsync("UPDATE identity.document_type SET submit_requirements=@json::jsonb WHERE code='CONTRACT'", new { json = "{\"requireAttachment\":true}" });
            // New scope avoids an EF tracked config from the previous read.
            await using var malformed = Fixture.App.Services.CreateAsyncScope();
            await Assert.ThrowsAsync<PortFlow.Shared.Domain.DomainException>(() => malformed.ServiceProvider.GetRequiredService<PortFlow.Identity.Api.IDocumentSubmitRequirementsQuery>().GetOverrideAsync("CONTRACT"));
        }
        finally { await ExecuteAsync("UPDATE identity.document_type SET submit_requirements=@saved::jsonb WHERE code='CONTRACT'", new { saved }); }
    }

}