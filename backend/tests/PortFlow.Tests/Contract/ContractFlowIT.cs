using System.Net;
using System.Text;
using System.Text.Json;

using Microsoft.Extensions.DependencyInjection;

using NodaTime;
using NodaTime.Text;

using PortFlow.Contract.Api;
using PortFlow.ESign.Api;
using PortFlow.Shared.Time;
using PortFlow.Tests.Support;
using PortFlow.Tests.Support.Security;

namespace PortFlow.Tests.Contract;

public sealed partial class ContractFlowIT(IntegrationFixture fixture) : IntegrationTest(fixture)
{
    private LocalDate Today { get; set; }

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        ((ContractTestClock)scope.ServiceProvider.GetRequiredService<IBusinessClock>()).OffsetDays = 0;
        Today = scope.ServiceProvider.GetRequiredService<IBusinessClock>().Today();
        await ExecuteAsync("UPDATE identity.document_type SET requires_esign=false WHERE code='CONTRACT'");
    }

    public override async Task DisposeAsync()
    {
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        ((ContractTestClock)scope.ServiceProvider.GetRequiredService<IBusinessClock>()).OffsetDays = 0;
        await ExecuteAsync("UPDATE identity.document_type SET requires_esign=true WHERE code='CONTRACT'");
        await base.DisposeAsync();
    }

    private async Task<Guid> Customer()
    {
        var id = Guid.NewGuid();
        await ExecuteAsync("""
 INSERT INTO customer.customer(id,code,name,tax_code,owner_department_id,created_by,updated_by,address,representative)
 VALUES(@id,@code,'Cty Test Hợp đồng',@tax,@dept,@actor,@actor,'TP.HCM','{"fullName":"Nguyễn Văn B","position":"Giám đốc"}'::jsonb)
 """, new { id, code = "TEST-" + id, tax = Random.Shared.NextInt64(1000000000, 9999999999).ToString(), dept = SeedUser.DEPT_KD, actor = SeedUser.SALES01.Id });
        return id;
    }

    private string ContractJson(Guid customer, LocalDate from, LocalDate to, int days = 30) => JsonSerializer.Serialize(new { customerId = customer, title = "Hợp đồng dịch vụ cảng", effectiveFrom = Iso(from), effectiveTo = Iso(to), value = new { amount = 300000000, currency = "VND" }, paymentTerms = new { paymentDays = days, method = "BANK_TRANSFER", note = "" }, serviceTerms = "Dịch vụ cảng theo thỏa thuận", services = new[] { new { serviceCode = "STO-CONT-DAY", mandatory = true } } });
    private static string Iso(LocalDate d) => LocalDatePattern.Iso.Format(d);
    private async Task<HttpResponseMessage> Send(SeedUser user, HttpMethod method, string route, string? json = null, string? key = null)
    {
        return await ClientAs(user).SendAsync(Json(method, route, json, method == HttpMethod.Post ? key ?? Guid.NewGuid().ToString() : key));
    }

    private static async Task<JsonElement> Expect(HttpResponseMessage response, HttpStatusCode status)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"Expected {status}, received {response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement;
    }

    private async Task<Guid> Create(Guid customer, LocalDate? from = null, LocalDate? to = null)
    {
        var body = await Expect(await Send(SeedUser.SALES01, HttpMethod.Post, "/api/v1/contracts", ContractJson(customer, from ?? Today.PlusDays(-5), to ?? Today.PlusDays(365))), HttpStatusCode.Created);
        return body.GetProperty("id").GetGuid();
    }

    private async Task<JsonElement> Get(Guid id) => await Expect(await Send(SeedUser.SALES01, HttpMethod.Get, $"/api/v1/contracts/{id}"), HttpStatusCode.OK);
    private async Task<JsonElement> Submit(Guid id) => await Expect(await Send(SeedUser.SALES01, HttpMethod.Post, $"/api/v1/contracts/{id}/submit"), HttpStatusCode.Accepted);
    private async Task Approve(string type, Guid id, params SeedUser[] approvers)
    {
        var instance = await ScalarAsync<Guid>("SELECT id FROM workflow.workflow_instance WHERE document_type=@type AND document_id=@id ORDER BY submitted_at DESC LIMIT 1", new { type, id });
        foreach (var user in approvers)
        {
            var step = await ScalarAsync<Guid>("SELECT id FROM workflow.step_instance WHERE instance_id=@instance AND status='PENDING' ORDER BY step_order LIMIT 1", new { instance });
            await Expect(await Send(user, HttpMethod.Post, $"/api/v1/workflow-instances/{instance}/steps/{step}/approve", "{}"), HttpStatusCode.OK);
        }
    }

    private async Task<Guid> Active(Guid customer, LocalDate? to = null)
    {
        var id = await Create(customer, to: to);
        await Submit(id);
        await Approve("CONTRACT", id, SeedUser.SALESMGR, SeedUser.LEGAL01, SeedUser.DIRECTOR);
        Assert.Equal("ACTIVE", (await Get(id)).GetProperty("status").GetString());
        return id;
    }

    private async Task<Guid> Addendum(Guid id, string type, LocalDate from, object changes)
    {
        var body = await Expect(await Send(SeedUser.SALES01, HttpMethod.Post, $"/api/v1/contracts/{id}/addenda", JsonSerializer.Serialize(new { type, effectiveFrom = Iso(from), changes })), HttpStatusCode.Created);
        return body.GetProperty("id").GetGuid();
    }

    private async Task SubmitAddendum(Guid id) => await Expect(await Send(SeedUser.SALES01, HttpMethod.Post, $"/api/v1/addenda/{id}/submit"), HttpStatusCode.Accepted);
    [Fact]
    public async Task SubmitApproveThreeStepsBecomesActive()
    {
        var id = await Create(await Customer());
        var submitted = await Submit(id);
        Assert.Equal("UNDER_REVIEW", submitted.GetProperty("status").GetString());
        Assert.Equal(1, submitted.GetProperty("workflow").GetProperty("currentStep").GetProperty("order").GetInt32());
        await Approve("CONTRACT", id, SeedUser.SALESMGR, SeedUser.LEGAL01, SeedUser.DIRECTOR);
        var detail = await Get(id);
        Assert.Equal("ACTIVE", detail.GetProperty("status").GetString());
        Assert.Equal(30, detail.GetProperty("currentTerms").GetProperty("paymentDays").GetInt32());
        var history = await Expect(await Send(SeedUser.SALES01, HttpMethod.Get, $"/api/v1/contracts/{id}/history"), HttpStatusCode.OK);
        Assert.Equal(4, history.GetArrayLength());
        var page = await Expect(await Send(SeedUser.SALES01, HttpMethod.Get, $"/api/v1/contracts?customerId={detail.GetProperty("customerId").GetGuid()}&status=ACTIVE"), HttpStatusCode.OK);
        Assert.Equal(1, page.GetProperty("total").GetInt64());
    }

    [Fact]
    public async Task RevisionResubmitAndVersionConflict()
    {
        var customer = await Customer();
        var id = await Create(customer);
        var first = await Submit(id);
        var instance = first.GetProperty("workflow").GetProperty("instanceId").GetGuid();
        var step = await ScalarAsync<Guid>("SELECT id FROM workflow.step_instance WHERE instance_id=@instance AND status='PENDING'", new { instance });
        await Expect(await Send(SeedUser.SALESMGR, HttpMethod.Post, $"/api/v1/workflow-instances/{instance}/steps/{step}/request-revision", "{\"comment\":\"Sửa thời hạn thanh toán\"}"), HttpStatusCode.OK);
        var detail = await Get(id);
        using var request = Json(HttpMethod.Put, $"/api/v1/contracts/{id}", ContractJson(customer, Today.PlusDays(-5), Today.PlusDays(365), 45));
        request.Headers.TryAddWithoutValidation("If-Match", "\"" + detail.GetProperty("version").GetInt64() + "\"");
        await Expect(await ClientAs(SeedUser.SALES01).SendAsync(request), HttpStatusCode.OK);
        var again = await Submit(id);
        Assert.Equal(instance, again.GetProperty("workflow").GetProperty("instanceId").GetGuid());
        Assert.Equal(2, again.GetProperty("revision").GetInt32());
        var diff = await Expect(await Send(SeedUser.SALES01, HttpMethod.Get, $"/api/v1/contracts/{id}/versions/diff?from=1&to=2"), HttpStatusCode.OK);
        Assert.Contains(diff.GetProperty("changes").EnumerateArray(), x => x.GetProperty("path").GetString() == "paymentTerms.paymentDays");
        var invalid = await Send(SeedUser.SALES01, HttpMethod.Put, $"/api/v1/contracts/{id}", ContractJson(customer, Today, Today.PlusYears(1)));
        Assert.Equal(HttpStatusCode.Conflict, invalid.StatusCode);
    }

    [Fact]
    public async Task SignatureRequiredStaysPending()
    {
        await ExecuteAsync("UPDATE identity.document_type SET requires_esign=true WHERE code='CONTRACT'");
        var id = await Create(await Customer());
        await Submit(id);
        await Approve("CONTRACT", id, SeedUser.SALESMGR, SeedUser.LEGAL01, SeedUser.DIRECTOR);
        var d = await Get(id);
        Assert.Equal("APPROVED", d.GetProperty("status").GetString());
        Assert.Equal("PENDING", d.GetProperty("signingState").GetString());
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        var due = await scope.ServiceProvider.GetRequiredService<IContractLifecycleService>().FindDueForActivationAsync(Today, 1000);
        Assert.DoesNotContain(id, due);
    }

    [Fact]
    public async Task DoubleSubmitReplayDoesNotDuplicateWorkflow()
    {
        var id = await Create(await Customer());
        var key = Guid.NewGuid().ToString();
        var a = await Expect(await Send(SeedUser.SALES01, HttpMethod.Post, $"/api/v1/contracts/{id}/submit", key: key), HttpStatusCode.Accepted);
        var b = await Send(SeedUser.SALES01, HttpMethod.Post, $"/api/v1/contracts/{id}/submit", key: key);
        Assert.Equal(HttpStatusCode.Accepted, b.StatusCode);
        Assert.Equal("true", b.Headers.GetValues("Idempotent-Replayed").Single());
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM workflow.workflow_instance WHERE document_id=@id", new { id }));
        Assert.Equal(HttpStatusCode.Conflict, (await Send(SeedUser.SALES01, HttpMethod.Post, $"/api/v1/contracts/{id}/submit")).StatusCode);
    }

    [Fact]
    public async Task RejectedContractCanOnlyBeCloned()
    {
        var id = await Create(await Customer());
        var s = await Submit(id);
        await Approve("CONTRACT", id, SeedUser.SALESMGR);
        var instance = s.GetProperty("workflow").GetProperty("instanceId").GetGuid();
        var step = await ScalarAsync<Guid>("SELECT id FROM workflow.step_instance WHERE instance_id=@instance AND status='PENDING'", new { instance });
        await Expect(await Send(SeedUser.LEGAL01, HttpMethod.Post, $"/api/v1/workflow-instances/{instance}/steps/{step}/reject", "{\"comment\":\"Điều khoản chưa phù hợp\"}"), HttpStatusCode.OK);
        var clone = await Expect(await Send(SeedUser.SALES01, HttpMethod.Post, $"/api/v1/contracts/{id}/clone"), HttpStatusCode.Created);
        Assert.Equal(id, clone.GetProperty("supersedesContractId").GetGuid());
        Assert.Equal("DRAFT", clone.GetProperty("status").GetString());
    }

    [Fact]
    public async Task PaymentTermsAndServicesUseEffectiveDates()
    {
        var id = await Active(await Customer());
        var a = await Addendum(id, "PAYMENT_TERMS", Today, new { paymentDays = 45, method = "BANK_TRANSFER", note = "Theo phụ lục" });
        await SubmitAddendum(a);
        await Approve("ADDENDUM", a, SeedUser.SALESMGR, SeedUser.LEGAL01, SeedUser.DIRECTOR);
        var old = await Expect(await Send(SeedUser.SALES01, HttpMethod.Get, $"/api/v1/contracts/{id}/terms?at={Iso(Today.PlusDays(-1))}"), HttpStatusCode.OK);
        var current = await Expect(await Send(SeedUser.SALES01, HttpMethod.Get, $"/api/v1/contracts/{id}/terms?at={Iso(Today)}"), HttpStatusCode.OK);
        Assert.Equal(30, old.GetProperty("paymentDays").GetInt32());
        Assert.Equal(45, current.GetProperty("paymentDays").GetInt32());
        var added = await Addendum(id, "SERVICE_ADDITION", Today, new { services = new[] { new { serviceCode = "REEFER_PLUGIN", mandatory = false } } });
        await SubmitAddendum(added);
        await Approve("ADDENDUM", added, SeedUser.SALESMGR, SeedUser.LEGAL01, SeedUser.DIRECTOR);
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        var query = scope.ServiceProvider.GetRequiredService<IContractQuery>();
        Assert.DoesNotContain(await query.GetServicesAtAsync(id, Today.PlusDays(-1)), s => s.ServiceCode == "REEFER_PLUGIN");
        Assert.Contains(await query.GetServicesAtAsync(id, Today), s => s.ServiceCode == "REEFER_PLUGIN");
    }

    [Fact]
    public async Task ExtensionReactivatesAndPriceChangePublishesEvent()
    {
        var id = await Active(await Customer(), Today.PlusDays(10));
        ((ContractTestClock)Fixture.App.Services.GetRequiredService<IBusinessClock>()).OffsetDays = 30;
        Today = Today.PlusDays(30);
        await using (var scope = Fixture.App.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IContractLifecycleService>().ExpireAsync(id, Today);
        var a = await Addendum(id, "EXTENSION", Today, new { newEffectiveTo = Iso(Today.PlusYears(1)) });
        await SubmitAddendum(a);
        await Approve("ADDENDUM", a, SeedUser.SALESMGR, SeedUser.DIRECTOR);
        Assert.Equal("ACTIVE", (await Get(id)).GetProperty("status").GetString());
        var price = await Addendum(id, "PRICE_CHANGE", Today, new { lines = new[] { new { serviceCode = "STO-CONT-DAY", unitPrice = 80000, currency = "VND" } } });
        await SubmitAddendum(price);
        await Approve("ADDENDUM", price, SeedUser.SALESMGR, SeedUser.LEGAL01, SeedUser.DIRECTOR);
        Assert.Equal(1, await CountAsync("SELECT count(DISTINCT serialized_event) FROM shared.event_publication WHERE event_type LIKE '%AddendumEffective,%' AND serialized_event LIKE @id", new { id = "%" + price + "%" }));
    }

    [Fact]
    public async Task CancelCascadesAndScopeIsEnforced()
    {
        var id = await Active(await Customer());
        var a = await Addendum(id, "PAYMENT_TERMS", Today.PlusDays(1), new { paymentDays = 45, method = "BANK_TRANSFER" });
        await SubmitAddendum(a);
        await Expect(await Send(SeedUser.SALESMGR, HttpMethod.Post, $"/api/v1/contracts/{id}/cancel", "{\"reason\":\"Khách hàng chấm dứt hợp tác\"}"), HttpStatusCode.OK);
        var detail = await Expect(await Send(SeedUser.SALES01, HttpMethod.Get, $"/api/v1/addenda/{a}"), HttpStatusCode.OK);
        Assert.Equal("CANCELLED", detail.GetProperty("status").GetString());
        var stranger = SeedUser.SALES01 with
        {
            Id = Guid.NewGuid(),
            Username = "outside",
            Department = "KT"
        };
        Assert.Equal(HttpStatusCode.NotFound, (await Send(stranger, HttpMethod.Get, $"/api/v1/contracts/{id}")).StatusCode);
    }

    [Fact]
    public async Task AttachmentsAndPdfRespectStatus()
    {
        var id = await Create(await Customer());
        using var content = new MultipartFormDataContent();
        content.Add(new StringContent("CONTRACT"), "entityType");
        content.Add(new StringContent(id.ToString()), "entityId");
        var file = new ByteArrayContent(Encoding.ASCII.GetBytes("%PDF-1.4\n%%EOF"));
        file.Headers.ContentType = new("application/pdf");
        content.Add(file, "file", "contract.pdf");
        using var upload = new HttpRequestMessage(HttpMethod.Post, "/api/v1/attachments")
        {
            Content = content
        };
        upload.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        await Expect(await ClientAs(SeedUser.SALES01).SendAsync(upload), HttpStatusCode.Created);
        var draft = await Send(SeedUser.SALES01, HttpMethod.Get, $"/api/v1/contracts/{id}/pdf");
        Assert.Equal(HttpStatusCode.OK, draft.StatusCode);
        Assert.Equal("true", draft.Headers.GetValues("X-Document-Draft").Single());
        await Submit(id);
        await Approve("CONTRACT", id, SeedUser.SALESMGR, SeedUser.LEGAL01, SeedUser.DIRECTOR);
        var final = await Send(SeedUser.SALES01, HttpMethod.Get, $"/api/v1/contracts/{id}/pdf");
        Assert.Equal(HttpStatusCode.OK, final.StatusCode);
        Assert.Equal("false", final.Headers.GetValues("X-Document-Draft").Single());
        Assert.Equal("application/pdf", final.Content.Headers.ContentType?.MediaType);
        var url = await Send(SeedUser.SALES01, HttpMethod.Get, $"/api/v1/attachments/{(await Get(id)).GetProperty("attachments")[0].GetProperty("id").GetGuid()}/download-url");
        Assert.Equal(HttpStatusCode.OK, url.StatusCode);
    }

    [Fact]
    public async Task SuspendedCustomerAndUnknownServiceRejected()
    {
        var customer = await Customer();
        var id = await Create(customer);
        await ExecuteAsync("UPDATE customer.customer SET status='SUSPENDED',status_reason='Test suspension reason' WHERE id=@customer", new { customer });
        Assert.Equal(HttpStatusCode.Conflict, (await Send(SeedUser.SALES01, HttpMethod.Post, $"/api/v1/contracts/{id}/submit")).StatusCode);
        var other = await Customer();
        var invalid = await Send(SeedUser.SALES01, HttpMethod.Post, "/api/v1/contracts", ContractJson(other, Today, Today.PlusYears(1)).Replace("STO-CONT-DAY", "UNKNOWN_SERVICE"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
    }

    [Fact]
    public async Task LifecycleActivatesExpiresAndAppliesFutureAddenda()
    {
        var id = await Create(await Customer(), Today.PlusDays(1), Today.PlusDays(30));
        await Submit(id);
        await Approve("CONTRACT", id, SeedUser.SALESMGR, SeedUser.LEGAL01, SeedUser.DIRECTOR);
        Assert.Equal("APPROVED", (await Get(id)).GetProperty("status").GetString());
        await using (var scope = Fixture.App.Services.CreateAsyncScope())
        {
            var life = scope.ServiceProvider.GetRequiredService<IContractLifecycleService>();
            Assert.DoesNotContain(id, await life.FindDueForActivationAsync(Today, 1000));
            Assert.Contains(id, await life.FindDueForActivationAsync(Today.PlusDays(1), 1000));
            await life.ActivateAsync(id, Today.PlusDays(1));
        }

        Assert.Equal("ACTIVE", (await Get(id)).GetProperty("status").GetString());
        var a = await Addendum(id, "PAYMENT_TERMS", Today.PlusDays(2), new { paymentDays = 60, method = "BANK_TRANSFER" });
        await SubmitAddendum(a);
        await Approve("ADDENDUM", a, SeedUser.SALESMGR, SeedUser.LEGAL01, SeedUser.DIRECTOR);
        Assert.Equal("APPROVED", (await Expect(await Send(SeedUser.SALES01, HttpMethod.Get, $"/api/v1/addenda/{a}"), HttpStatusCode.OK)).GetProperty("status").GetString());
        await using (var scope = Fixture.App.Services.CreateAsyncScope())
        {
            var life = scope.ServiceProvider.GetRequiredService<IContractLifecycleService>();
            await life.ApplyAddendumAsync(a, Today);
            Assert.Contains(a, await life.FindDueAddendaAsync(Today.PlusDays(2), 1000));
            await life.ApplyAddendumAsync(a, Today.PlusDays(2));
            await life.ApplyAddendumAsync(a, Today.PlusDays(2)); // repeat is a no-op
            await life.ExpireAsync(id, Today.PlusDays(31));
        }

        Assert.Equal("EXPIRED", (await Get(id)).GetProperty("status").GetString());
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM contract.contract_terms WHERE source_addendum_id=@a", new { a }));
    }

    [Fact]
    public async Task StaleEtagAndCriticalMetadataAreRejected()
    {
        var customer = await Customer();
        var id = await Create(customer);
        var initial = await Get(id);
        var etag = "\"" + initial.GetProperty("version").GetInt64() + "\"";
        async Task<HttpResponseMessage> Update(int days)
        {
            var request = Json(HttpMethod.Put, $"/api/v1/contracts/{id}", ContractJson(customer, Today.PlusDays(-5), Today.PlusDays(365), days));
            request.Headers.TryAddWithoutValidation("If-Match", etag);
            return await ClientAs(SeedUser.SALES01).SendAsync(request);
        }

        await Expect(await Update(45), HttpStatusCode.OK);
        var stale = await Update(60);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("CTR_VERSION_CONFLICT", await ErrorCodeAsync(stale));
        await Submit(id);
        await Approve("CONTRACT", id, SeedUser.SALESMGR, SeedUser.LEGAL01, SeedUser.DIRECTOR);
        var patched = await Expect(await Send(SeedUser.SALES01, HttpMethod.Patch, $"/api/v1/contracts/{id}/metadata", """{"title":"Tên mới"}"""), HttpStatusCode.OK);
        Assert.Equal("Tên mới", patched.GetProperty("title").GetString());
        var critical = await Send(SeedUser.SALES01, HttpMethod.Patch, $"/api/v1/contracts/{id}/metadata", """{"effectiveTo":"2099-01-01"}""");
        Assert.Equal("CTR_CRITICAL_FIELD_READONLY", await ErrorCodeAsync(critical));
    }

    [Fact]
    public async Task AddendumRevisionAndPendingExtensionGuard()
    {
        var id = await Active(await Customer(), Today.PlusDays(20));
        var a = await Addendum(id, "EXTENSION", Today, new { newEffectiveTo = Iso(Today.PlusYears(1)) });
        await SubmitAddendum(a);
        var instance = await ScalarAsync<Guid>("SELECT id FROM workflow.workflow_instance WHERE document_id=@a", new { a });
        var step = await ScalarAsync<Guid>("SELECT id FROM workflow.step_instance WHERE instance_id=@instance AND status='PENDING'", new { instance });
        await Expect(await Send(SeedUser.SALESMGR, HttpMethod.Post, $"/api/v1/workflow-instances/{instance}/steps/{step}/request-revision", """{"comment":"Điều chỉnh ngày gia hạn"}"""), HttpStatusCode.OK);
        var raw = JsonSerializer.Serialize(new { effectiveFrom = Iso(Today), changes = new { newEffectiveTo = Iso(Today.PlusYears(2)) } });
        await Expect(await Send(SeedUser.SALES01, HttpMethod.Put, $"/api/v1/addenda/{a}", raw), HttpStatusCode.OK);
        await SubmitAddendum(a);
        Assert.Equal(2, await ScalarAsync<int>("SELECT round FROM workflow.workflow_instance WHERE id=@instance", new { instance }));
        var pending = await Send(SeedUser.SALES01, HttpMethod.Post, $"/api/v1/contracts/{id}/addenda", JsonSerializer.Serialize(new { type = "EXTENSION", effectiveFrom = Iso(Today), changes = new { newEffectiveTo = Iso(Today.PlusYears(3)) } }));
        Assert.Equal("ADD_EXTENSION_PENDING", await ErrorCodeAsync(pending));
        await Approve("ADDENDUM", a, SeedUser.SALESMGR, SeedUser.DIRECTOR);
        var pdf = await Send(SeedUser.SALES01, HttpMethod.Get, $"/api/v1/addenda/{a}/pdf");
        Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);
        Assert.Equal("false", pdf.Headers.GetValues("X-Document-Draft").Single());
    }
}