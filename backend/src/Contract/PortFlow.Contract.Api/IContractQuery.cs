using NodaTime;
using PortFlow.Shared.Security;
using PortFlow.Shared.Web;

namespace PortFlow.Contract.Api;

public sealed record CustomerContract(Guid Id, string Number, string Title, string Status,
    LocalDate EffectiveFrom, LocalDate EffectiveTo);
public sealed record CustomerContracts(long Total, IReadOnlyDictionary<string, long> ByStatus,
    IReadOnlyList<CustomerContract> Items, IReadOnlyList<CustomerContract> ExpiringSoon);

public partial interface IContractQuery
{
    Task<CustomerContracts> OverviewByCustomerAsync(Guid customerId, ICurrentUser actor, CancellationToken ct = default);
    Task<PageResponse<CustomerContract>> ListByCustomerAsync(Guid customerId, ICurrentUser actor, int page, int size, CancellationToken ct = default);
    Task<IReadOnlyList<Guid>> IdsByCustomerAsync(Guid customerId, ICurrentUser actor, CancellationToken ct = default);
}
