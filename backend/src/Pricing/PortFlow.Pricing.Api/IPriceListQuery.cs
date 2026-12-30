using NodaTime;
using PortFlow.Shared.Security;
using PortFlow.Shared.Web;

namespace PortFlow.Pricing.Api;

public sealed record CustomerPriceList(Guid Id, string Code, string ServiceType, string Name, int Version,
    string Status, LocalDate ValidFrom, LocalDate? ValidTo, string Currency);
public sealed record CustomerPriceLists(IReadOnlyList<CustomerPriceList> Effective);

public interface IPriceListQuery
{
    Task<CustomerPriceLists> OverviewByCustomerAsync(Guid customerId, ICurrentUser actor, CancellationToken ct = default);
    Task<PageResponse<CustomerPriceList>> ListByCustomerAsync(Guid customerId, ICurrentUser actor, int page, int size, CancellationToken ct = default);
}
