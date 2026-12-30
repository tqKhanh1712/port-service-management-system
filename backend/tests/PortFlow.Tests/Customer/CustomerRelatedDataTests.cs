using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PortFlow.Billing.Api;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Security;
using PortFlow.Shared.Web;
using PortFlow.Tests.Support;
using PortFlow.Tests.Support.Security;

namespace PortFlow.Tests.Customer;

/// <summary>Tests Customer's side of the Billing contract, not a Billing implementation.</summary>
public sealed class CustomerRelatedDataTests(IntegrationFixture fixture) : CustomerIntegrationTest(fixture)
{
    [Fact]
    public async Task Payment_read_adapter_receives_customer_actor_and_page_and_returns_its_data()
    {
        var customerId = await CreateCustomer();
        var adapter = new PaymentReadAdapter();
        await using var app = WithPayments(adapter);
        using var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = AuthenticationHeaderValue.Parse(TestJwtIssuer.Bearer(SeedUser.SALES01));

        using var response = await client.GetAsync($"/api/v1/customers/{customerId}/payment-sheets?page=2&size=5");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await ReadJsonAsync(response);
        Assert.Equal(11, body.GetProperty("total").GetInt64());
        Assert.Equal(2, body.GetProperty("page").GetInt32());
        Assert.Equal("USD", body.GetProperty("items")[0].GetProperty("currency").GetString());
        Assert.Equal((customerId, SeedUser.SALES01.Id, 2, 5), adapter.LastCall);

        using var overview = await client.GetAsync($"/api/v1/customers/{customerId}/overview");
        var summary = (await ReadJsonAsync(overview)).GetProperty("paymentSheets");
        Assert.Equal(11, summary.GetProperty("total").GetInt64());
        Assert.Equal(JsonValueKind.Null, summary.GetProperty("outstandingTotal").ValueKind);
        Assert.Equal("USD", summary.GetProperty("latest")[0].GetProperty("currency").GetString());
    }

    [Fact]
    public async Task Payment_read_is_not_called_for_invalid_pagination_or_invisible_customer()
    {
        var customerId = await CreateCustomer();
        var adapter = new PaymentReadAdapter();
        await using var app = WithPayments(adapter);
        using var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = AuthenticationHeaderValue.Parse(TestJwtIssuer.Bearer(SeedUser.SALES01));
        using var invalid = await client.GetAsync($"/api/v1/customers/{customerId}/payment-sheets?page=-1");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
        await ExecuteAsync("UPDATE customer.customer SET owner_department_id=@department WHERE id=@customerId",
            new { customerId, department = Guid.NewGuid() });
        using var outside = await client.GetAsync($"/api/v1/customers/{customerId}/payment-sheets");
        Assert.Equal(HttpStatusCode.NotFound, outside.StatusCode);
        using var overview = await client.GetAsync($"/api/v1/customers/{customerId}/overview");
        Assert.Equal(HttpStatusCode.NotFound, overview.StatusCode);
        Assert.Equal(0, adapter.Calls);
    }

    private WebApplicationFactory<Program> WithPayments(PaymentReadAdapter adapter) =>
        Fixture.App.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<IPaymentSheetQuery>();
            services.AddSingleton<IPaymentSheetQuery>(adapter);
        }));

    private async Task<Guid> CreateCustomer()
    {
        using var request = Json(HttpMethod.Post, "/api/v1/customers", JsonSerializer.Serialize(new
        {
            name = "Customer adapter acceptance",
            taxCode = Random.Shared.NextInt64(1000000000, 9999999999).ToString(),
            contacts = Array.Empty<object>(),
        }), Guid.NewGuid().ToString());
        using var response = await ClientAs(SeedUser.SALES01).SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await ReadJsonAsync(response)).GetProperty("id").GetGuid();
    }

    private sealed class PaymentReadAdapter : IPaymentSheetQuery
    {
        public int Calls { get; private set; }
        public (Guid CustomerId, Guid ActorId, int Page, int Size) LastCall { get; private set; }
        private readonly CustomerPaymentSheet _sheet = new(Guid.NewGuid(), "ADAPTER-11", "ISSUED", 100m, "USD");
        public Task<CustomerPaymentSheets> OverviewByCustomerAsync(Guid customerId, ICurrentUser actor, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(new CustomerPaymentSheets(11, null, [_sheet]));
        }
        public Task<PageResponse<CustomerPaymentSheet>> ListByCustomerAsync(Guid customerId, ICurrentUser actor,
            int page, int size, CancellationToken ct = default)
        {
            Calls++;
            LastCall = (customerId, actor.Id, page, size);
            return Task.FromResult(new PageResponse<CustomerPaymentSheet>([_sheet], 11, page, size));
        }
    }
}
