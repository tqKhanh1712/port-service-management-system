using PortFlow.Customer.Api;
using PortFlow.Customer.Domain;
using PortFlow.Customer.Infrastructure;
using PortFlow.Identity.Api;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Security;

namespace PortFlow.Customer.Application;

public interface ICustomerAccess
{
    Task<Guid?> DepartmentAsync(ICurrentUser actor, CancellationToken ct, bool write = false);
    Task<CustomerSnapshot> GetAsync(ICurrentUser actor, Guid id, CancellationToken ct);
}

public sealed class CustomerAccess(IDataScopeQuery scopes, CustomerReadRepository read) : ICustomerAccess
{
    public Task<Guid?> DepartmentAsync(ICurrentUser actor, CancellationToken ct, bool write = false)
    {
        if (!write && actor.Permissions.Contains(Permission.CUSTOMER_READ_ALL)) return Task.FromResult<Guid?>(null);
        return scopes.DepartmentFilterAsync(actor, ct);
    }

    public async Task<CustomerSnapshot> GetAsync(ICurrentUser actor, Guid id, CancellationToken ct) =>
        await read.FindAsync(id, await DepartmentAsync(actor, ct), ct)
        ?? throw new DomainException(CustomerError.CUS_NOT_FOUND);
}
