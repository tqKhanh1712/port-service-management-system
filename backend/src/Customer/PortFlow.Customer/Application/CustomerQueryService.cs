using PortFlow.Customer.Api;
using PortFlow.Customer.Infrastructure;
using PortFlow.Identity.Api;
using PortFlow.Shared.Persistence;

namespace PortFlow.Customer.Application;

public sealed class CustomerQueryService(CustomerReadRepository read, ITransactionRunner transactions, CustomerQuery targets)
    : ICustomerQuery, IScopeResolver
{
    public Task<IReadOnlyList<CustomerTarget>> SearchAsync(string? q, Guid? department, CancellationToken ct = default) => targets.SearchAsync(q, department, ct);
    public Task<CustomerTarget?> FindAsync(Guid id, CancellationToken ct = default) => targets.FindAsync(id, ct);
    public string ResourceType => "CUSTOMER";
    public async Task<bool> ExistsAsync(Guid customerId, CancellationToken ct = default) =>
        await GetSummaryAsync(customerId, ct) is not null;
    public async Task<bool> IsActiveAsync(Guid customerId, CancellationToken ct = default) =>
        (await GetSummaryAsync(customerId, ct))?.Status == "ACTIVE";
    public async Task<CustomerSummary?> GetSummaryAsync(Guid customerId, CancellationToken ct = default) =>
        (await read.SummariesAsync([customerId], ct)).GetValueOrDefault(customerId);
    public Task<IReadOnlyDictionary<Guid, CustomerSummary>> GetSummariesAsync(IEnumerable<Guid> ids, CancellationToken ct = default) =>
        read.SummariesAsync(ids, ct);
    public async Task<Guid?> OwnerDepartmentOfAsync(Guid id, CancellationToken ct) =>
        (await GetSummaryAsync(id, ct))?.OwnerDepartmentId;
    public Task EnsureCanSignNewContractAsync(Guid customerId, CancellationToken ct = default)
    {
        transactions.RequireTransaction();
        return read.EnsureActiveWithLockAsync(customerId, ct);
    }
}
