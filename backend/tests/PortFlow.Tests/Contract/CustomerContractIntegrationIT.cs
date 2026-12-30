using System.Net;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NodaTime;
using NodaTime.Text;
using PortFlow.Contract.Application;
using PortFlow.Customer.Api;
using PortFlow.Customer.Api.Events;
using PortFlow.Shared.Config;
using PortFlow.Tests.Support;
using PortFlow.Tests.Support.Security;

namespace PortFlow.Tests.Contract;

/// <summary>Real Customer HTTP + Contract HTTP + F01 requirements + F03 callbacks, isolated database.
/// No signing or Pricing preflight is exercised by these scenarios.</summary>
public sealed class CustomerContractIntegrationIT(IntegrationFixture fixture) : IntegrationTest(fixture)
{
    private WebApplicationFactory<Program> _app = null!;
    private readonly List<HttpClient> _clients = [];
    private LocalDate Today => SystemClock.Instance.GetCurrentInstant().InZone(DateTimeZoneProviders.Tzdb["Asia/Ho_Chi_Minh"]).Date;
    private static string Iso(LocalDate day) => LocalDatePattern.Iso.Format(day);

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _app = Fixture.App.WithWebHostBuilder(b => b.ConfigureServices(s =>
        {
            s.RemoveAll<ISubmitRequirementsSource>();
            s.AddScoped<ISubmitRequirementsSource, IdentitySubmitRequirementsAdapter>();
        }));
        await ExecuteAsync("UPDATE identity.document_type SET requires_esign=false WHERE code='CONTRACT'");
    }
    public override async Task DisposeAsync()
    {
        _clients.ForEach(c => c.Dispose());
        await _app.DisposeAsync();
        await ExecuteAsync("UPDATE identity.document_type SET requires_esign=true WHERE code='CONTRACT'");
        await base.DisposeAsync();
    }
    private HttpClient As(SeedUser user)
    {
        var client = _app.CreateClient();
        client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", TestJwtIssuer.Bearer(user));
        _clients.Add(client);
        return client;
    }
    private Task<HttpResponseMessage> Post(SeedUser user, string path, object? payload = null) =>
        As(user).SendAsync(Json(HttpMethod.Post, path, payload is null ? null : JsonSerializer.Serialize(payload), Guid.NewGuid().ToString()));
    private async Task<JsonElement> Ok(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.OK)
    {
        var json = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"Expected {status}; received {response.StatusCode}: {json}");
        return JsonDocument.Parse(json).RootElement;
    }
    private async Task<Guid> Customer()
    {
        var customer = await Ok(await Post(SeedUser.SALES01, "/api/v1/customers", new
        {
            name = "Customer Contract integration", taxCode = Random.Shared.NextInt64(1000000000, 9999999999).ToString(),
            address = "Original address", representative = new { fullName = "Original representative", position = "Director" },
        }), HttpStatusCode.Created);
        return customer.GetProperty("id").GetGuid();
    }
    private object Draft(Guid customer) => new
    {
        customerId = customer, title = "F02 F04 real integration", effectiveFrom = Iso(Today.PlusDays(-1)), effectiveTo = Iso(Today.PlusDays(25)),
        value = new { amount = 1000, currency = "VND" }, paymentTerms = new { paymentDays = 30, method = "BANK_TRANSFER" },
        serviceTerms = "Agreed services", services = new[] { new { serviceCode = "STO-CONT-DAY", mandatory = true } },
    };
    private async Task<Guid> Contract(Guid customer) =>
        (await Ok(await Post(SeedUser.SALES01, "/api/v1/contracts", Draft(customer)), HttpStatusCode.Created)).GetProperty("id").GetGuid();
    private async Task Approve(Guid id)
    {
        var instance = await ScalarAsync<Guid>("SELECT id FROM workflow.workflow_instance WHERE document_id=@id ORDER BY submitted_at DESC LIMIT 1", new { id });
        foreach (var actor in new[] { SeedUser.SALESMGR, SeedUser.LEGAL01, SeedUser.DIRECTOR })
        {
            var step = await ScalarAsync<Guid>("SELECT id FROM workflow.step_instance WHERE instance_id=@instance AND status='PENDING' ORDER BY step_order LIMIT 1", new { instance });
            await Ok(await Post(actor, $"/api/v1/workflow-instances/{instance}/steps/{step}/approve", new { }));
        }
    }
    private Task<HttpResponseMessage> Suspend(Guid id) => Post(SeedUser.SALESMGR, $"/api/v1/customers/{id}/suspend", new { reason = "Pending customer reconciliation" });
    private static async Task NotActive(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("CTR_CUSTOMER_NOT_ACTIVE", await ErrorCodeAsync(response));
    }

    [Fact]
    public async Task Suspension_blocks_create_clone_change_customer_submit_and_resubmit_without_partial_writes()
    {
        var customer = await Customer();
        var id = await Contract(customer);
        var other = await Contract(await Customer());
        await Ok(await Suspend(customer));
        await NotActive(await Post(SeedUser.SALES01, "/api/v1/contracts", Draft(customer)));
        await NotActive(await Post(SeedUser.SALES01, $"/api/v1/contracts/{id}/clone"));
        await NotActive(await Post(SeedUser.SALES01, $"/api/v1/contracts/{id}/submit"));
        await NotActive(await As(SeedUser.SALES01).SendAsync(Json(HttpMethod.Put, $"/api/v1/contracts/{other}", JsonSerializer.Serialize(Draft(customer)))));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM workflow.workflow_instance WHERE document_id=@id", new { id }));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM contract.contract_version WHERE contract_id=@id", new { id }));
        await Ok(await Post(SeedUser.SALESMGR, $"/api/v1/customers/{customer}/reactivate", new { reason = "Resolved" }));
        await Ok(await Post(SeedUser.SALES01, $"/api/v1/contracts/{id}/submit"), HttpStatusCode.Accepted);
        var instance = await ScalarAsync<Guid>("SELECT id FROM workflow.workflow_instance WHERE document_id=@id", new { id });
        var step = await ScalarAsync<Guid>("SELECT id FROM workflow.step_instance WHERE instance_id=@instance AND status='PENDING'", new { instance });
        await Ok(await Post(SeedUser.SALESMGR, $"/api/v1/workflow-instances/{instance}/steps/{step}/request-revision", new { comment = "Revise contract content" }));
        await Ok(await Suspend(customer));
        await NotActive(await Post(SeedUser.SALES01, $"/api/v1/contracts/{id}/submit"));
        Assert.Equal(1, await ScalarAsync<int>("SELECT revision FROM contract.contract WHERE id=@id", new { id }));
    }

    [Fact]
    public async Task Approved_pdf_keeps_customer_snapshot_and_suspension_allows_existing_addendum_with_persisted_files()
    {
        var customer = await Customer();
        var id = await Contract(customer);
        await Ok(await Post(SeedUser.SALES01, $"/api/v1/contracts/{id}/submit"), HttpStatusCode.Accepted);
        await Approve(id);
        var original = await As(SeedUser.SALES01).GetByteArrayAsync($"/api/v1/contracts/{id}/pdf");
        var snapshot = await ScalarAsync<string>("SELECT snapshot::text FROM contract.approved_document WHERE document_id=@id", new { id });
        using var document = JsonDocument.Parse(snapshot);
        Assert.Equal("Original address", document.RootElement.GetProperty("customer").GetProperty("address").GetString());
        Assert.Equal("Original representative", document.RootElement.GetProperty("customer").GetProperty("representativeName").GetString());
        using var update = Json(HttpMethod.Put, $"/api/v1/customers/{customer}", """{"name":"Changed customer","address":"Changed address","representative":{"fullName":"Changed representative"}}""");
        update.Headers.Add("If-Match", "\"0\"");
        await Ok(await As(SeedUser.SALES01).SendAsync(update));
        await Ok(await Suspend(customer));
        var detail = await Ok(await As(SeedUser.SALES01).GetAsync($"/api/v1/contracts/{id}"));
        Assert.Equal("ACTIVE", detail.GetProperty("status").GetString());
        Assert.Equal(original, await As(SeedUser.SALES01).GetByteArrayAsync($"/api/v1/contracts/{id}/pdf"));
        var addendum = await Ok(await Post(SeedUser.SALES01, $"/api/v1/contracts/{id}/addenda", new
        {
            type = "PAYMENT_TERMS", effectiveFrom = Iso(Today), changes = new { paymentDays = 45, method = "BANK_TRANSFER" },
        }), HttpStatusCode.Created);
        var aid = addendum.GetProperty("id").GetGuid();
        using var upload = new HttpRequestMessage(HttpMethod.Post, "/api/v1/attachments");
        upload.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var multipart = new MultipartFormDataContent();
        multipart.Add(new StringContent("ADDENDUM"), "entityType");
        multipart.Add(new StringContent(aid.ToString()), "entityId");
        var file = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes("%PDF-1.4 test attachment"));
        file.Headers.ContentType = new("application/pdf");
        multipart.Add(file, "file", "agreement.pdf");
        upload.Content = multipart;
        await Ok(await As(SeedUser.SALES01).SendAsync(upload), HttpStatusCode.Created);
        var reloaded = await Ok(await As(SeedUser.SALES01).GetAsync($"/api/v1/addenda/{aid}"));
        var uploadedFileName = Assert.Single(reloaded.GetProperty("attachments").EnumerateArray()).GetProperty("fileName").GetString();
        Assert.NotNull(uploadedFileName);
        Assert.EndsWith("_agreement.pdf", uploadedFileName);
        await Ok(await Post(SeedUser.SALES01, $"/api/v1/addenda/{aid}/submit"), HttpStatusCode.Accepted);
        await Approve(aid);
        Assert.Equal(45, (await Ok(await As(SeedUser.SALES01).GetAsync($"/api/v1/contracts/{id}"))).GetProperty("paymentTerms").GetProperty("paymentDays").GetInt32());
        Assert.Equal(original, await As(SeedUser.SALES01).GetByteArrayAsync($"/api/v1/contracts/{id}/pdf"));
    }

    [Fact]
    public async Task Overview_never_leaks_other_department_contracts_and_returns_linkable_alerts()
    {
        var customer = await Customer();
        var visible = await Contract(customer);
        await Ok(await Post(SeedUser.SALES01, $"/api/v1/contracts/{visible}/submit"), HttpStatusCode.Accepted);
        await Approve(visible);
        var hidden = await Contract(customer);
        await ExecuteAsync("UPDATE contract.contract SET owner_department_id=@department WHERE id=@hidden", new { hidden, department = SeedUser.DEPT_PC });
        var overview = await Ok(await As(SeedUser.SALES01).GetAsync($"/api/v1/customers/{customer}/overview"));
        Assert.Equal(1, overview.GetProperty("contracts").GetProperty("total").GetInt64());
        Assert.Equal(visible, Assert.Single(overview.GetProperty("alerts").EnumerateArray()).GetProperty("documentId").GetGuid());
        var all = await Ok(await As(SeedUser.DIRECTOR).GetAsync($"/api/v1/customers/{customer}/overview"));
        Assert.Equal(2, all.GetProperty("contracts").GetProperty("total").GetInt64());
    }

    [Fact]
    public async Task Create_waiting_for_customer_lock_observes_committed_suspension()
    {
        var customer = await Customer();
        await using var source = Fixture.NewDataSource();
        await using var connection = await source.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await connection.ExecuteAsync("SELECT id FROM customer.customer WHERE id=@customer FOR UPDATE", new { customer }, transaction);
        var attempt = Post(SeedUser.SALES01, "/api/v1/contracts", Draft(customer));
        // Observe the actual PostgreSQL lock wait rather than relying on a scheduling delay.
        for (var tries = 0; ; tries++)
        {
            if (await CountAsync("SELECT count(*) FROM pg_stat_activity WHERE datname=current_database() AND wait_event_type='Lock' AND query LIKE '%FOR SHARE%'") > 0) break;
            Assert.True(tries < 100, "Contract create never reached the Customer lock");
            await Task.Delay(20);
        }
        await connection.ExecuteAsync("UPDATE customer.customer SET status='SUSPENDED',status_reason='Concurrent suspension' WHERE id=@customer", new { customer }, transaction);
        await transaction.CommitAsync();
        await NotActive(await attempt);
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM contract.contract WHERE customer_id=@customer", new { customer }));
    }

    [Fact]
    public void Older_customer_suspended_publications_can_still_be_deserialized()
    {
        var oldEvent = new { metadata = new { eventId = Guid.NewGuid(), occurredAt = "2026-11-15T00:00:00Z", actorId = Guid.NewGuid(), actorName = "Test", correlationId = "replay" }, customerId = Guid.NewGuid(), code = "KH000001", reason = "Suspended customer" };
        var replay = JsonSerializer.Deserialize<CustomerSuspended>(JsonSerializer.Serialize(oldEvent), JsonConfig.Options)!;
        Assert.Equal(oldEvent.customerId, replay.CustomerId);
        Assert.Null(replay.Before);
        Assert.Null(replay.After);
    }
}
