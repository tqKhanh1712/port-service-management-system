using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using PortFlow.Billing.Api;
using PortFlow.Contract.Api;
using PortFlow.Customer.Api;
using PortFlow.Customer.Application;
using PortFlow.Customer.Domain;
using PortFlow.Customer.Infrastructure;
using PortFlow.Identity.Api;
using PortFlow.Pricing.Api;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Idempotency;
using PortFlow.Shared.Security;
using PortFlow.Shared.Web;

namespace PortFlow.Customer.Web;

[ApiController]
[Route("api/v1/customers")]
public sealed class CustomerController(CustomerService service, CustomerReadRepository read, ICustomerAccess access,
    CustomerOverviewQuery overview, CustomerHistory history, ICurrentUserProvider users) : ControllerBase
{
    [HttpGet]
    [RequirePermission(Permission.CUSTOMER_READ)]
    public async Task<PageResponse<CustomerListItem>> List([FromQuery] string? q, [FromQuery] string? status,
        [FromQuery] int page = 0, [FromQuery] int size = 20, [FromQuery] string? sort = null) =>
        await read.ListAsync(new(q, status, page, size, sort),
            await access.DepartmentAsync(users.Current(), HttpContext.RequestAborted), HttpContext.RequestAborted);

    [HttpGet("{id:guid}")]
    [RequirePermission(Permission.CUSTOMER_READ)]
    public async Task<ActionResult<CustomerSnapshot>> Get(Guid id) =>
        Respond(await access.GetAsync(users.Current(), id, HttpContext.RequestAborted));

    [HttpPost]
    [Idempotent]
    [RequirePermission(Permission.CUSTOMER_CREATE)]
    public async Task<ActionResult<CustomerSnapshot>> Create([FromBody] CreateCustomerCommand request)
    {
        var customer = await service.CreateAsync(users.Current(), request, HttpContext.RequestAborted);
        Response.Headers.ETag = Quote(customer.Version);
        return CreatedAtAction(nameof(Get), new { id = customer.Id }, customer);
    }

    [HttpPut("{id:guid}")]
    [RequirePermission(Permission.CUSTOMER_UPDATE)]
    public async Task<ActionResult<CustomerSnapshot>> Update(Guid id, [FromBody] UpdateCustomerCommand request) =>
        Respond(await service.UpdateAsync(users.Current(), id, ParseVersion(Request.Headers.IfMatch.ToString()), request, HttpContext.RequestAborted));

    [HttpPost("{id:guid}/suspend")]
    [Idempotent]
    [RequirePermission(Permission.CUSTOMER_SUSPEND)]
    public async Task<ActionResult<CustomerSnapshot>> Suspend(Guid id, [FromBody] StatusRequest request) =>
        Respond(await service.ChangeStatusAsync(users.Current(), id, true, request.Reason, HttpContext.RequestAborted));

    [HttpPost("{id:guid}/reactivate")]
    [Idempotent]
    [RequirePermission(Permission.CUSTOMER_SUSPEND)]
    public async Task<ActionResult<CustomerSnapshot>> Reactivate(Guid id, [FromBody] StatusRequest request) =>
        Respond(await service.ChangeStatusAsync(users.Current(), id, false, request.Reason, HttpContext.RequestAborted));

    [HttpGet("check-tax-code")]
    [RequirePermission(Permission.CUSTOMER_CREATE)]
    public async Task<TaxCodeCheck> CheckTaxCode([FromQuery] string? taxCode)
    {
        var normalized = TaxCode.Of(taxCode).Value;
        return new(normalized, await read.TaxCodeExistsAsync(normalized, HttpContext.RequestAborted));
    }

    [HttpGet("{id:guid}/overview")]
    [RequirePermission(Permission.CUSTOMER_READ)]
    public Task<CustomerOverview> Overview(Guid id) => overview.GetAsync(id, users.Current(), HttpContext.RequestAborted);

    [HttpGet("{id:guid}/history")]
    [RequirePermission(Permission.CUSTOMER_READ)]
    public async Task<PageResponse<CustomerHistoryItem>> History(Guid id, [FromQuery] int page = 0, [FromQuery] int size = 20)
    {
        await access.GetAsync(users.Current(), id, HttpContext.RequestAborted);
        return await history.ListAsync(id, page, size, HttpContext.RequestAborted);
    }

    [HttpGet("{id:guid}/contracts")]
    [RequirePermission(Permission.CUSTOMER_READ)]
    [RequirePermission(Permission.CONTRACT_READ)]
    public async Task<PageResponse<CustomerContract>> Contracts(Guid id, [FromQuery] int page = 0, [FromQuery] int size = 20)
    {
        await access.GetAsync(users.Current(), id, HttpContext.RequestAborted);
        new CustomerSearch(Page: page, Size: size).Validate();
        return await Provider<IContractQuery>().ListByCustomerAsync(id, users.Current(), page, size, HttpContext.RequestAborted);
    }

    [HttpGet("{id:guid}/price-lists")]
    [RequirePermission(Permission.CUSTOMER_READ)]
    [RequirePermission(Permission.PRICE_LIST_READ)]
    public async Task<PageResponse<CustomerPriceList>> Prices(Guid id, [FromQuery] int page = 0, [FromQuery] int size = 20)
    {
        await access.GetAsync(users.Current(), id, HttpContext.RequestAborted);
        new CustomerSearch(Page: page, Size: size).Validate();
        return await Provider<IPriceListQuery>().ListByCustomerAsync(id, users.Current(), page, size, HttpContext.RequestAborted);
    }

    [HttpGet("{id:guid}/payment-sheets")]
    [RequirePermission(Permission.CUSTOMER_READ)]
    [RequirePermission(Permission.PAYMENT_SHEET_READ)]
    public async Task<PageResponse<CustomerPaymentSheet>> Payments(Guid id, [FromQuery] int page = 0, [FromQuery] int size = 20)
    {
        await access.GetAsync(users.Current(), id, HttpContext.RequestAborted);
        new CustomerSearch(Page: page, Size: size).Validate();
        return await Provider<IPaymentSheetQuery>().ListByCustomerAsync(id, users.Current(), page, size, HttpContext.RequestAborted);
    }

    private T Provider<T>() where T : class => HttpContext.RequestServices.GetService(typeof(T)) as T
        ?? throw new DomainException(new ErrorCode("CUS_RELATED_DATA_UNAVAILABLE", System.Net.HttpStatusCode.ServiceUnavailable,
            "Related module is not available"));

    private ActionResult<CustomerSnapshot> Respond(CustomerSnapshot customer)
    {
        Response.Headers.ETag = Quote(customer.Version);
        return Ok(customer);
    }

    private static string Quote(long version) => "\"" + version.ToString(CultureInfo.InvariantCulture) + "\"";

    public static long ParseVersion(string value)
    {
        value = value.Trim();
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"') value = value[1..^1];
        if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var version) || version < 0)
            throw new DomainException(SysErrorCode.SYS_VALIDATION, "If-Match must contain one non-negative customer version");
        return version;
    }

    public sealed record StatusRequest(string? Reason);
    public sealed record TaxCodeCheck(string TaxCode, bool Exists);
}
