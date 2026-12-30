using PortFlow.Contract.Domain;
using PortFlow.Customer.Api;
using PortFlow.Shared.Domain;

namespace PortFlow.Contract.Infrastructure;

/// <summary>F04 create/submit handlers must invoke this inside their write transaction. Existing-contract billing must not use it.</summary>
public sealed class ContractCustomerGuard(ICustomerQuery customers)
{
    public async Task EnsureCanCreateOrSubmitAsync(Guid customerId, CancellationToken ct = default)
    {
        try { await customers.EnsureCanSignNewContractAsync(customerId, ct); }
        catch (DomainException ex) when (ex.Code.Code is "CUS_SUSPENDED" or "CUS_NOT_FOUND")
        {
            throw new DomainException(ContractErrorCode.CTR_CUSTOMER_NOT_ACTIVE);
        }
    }
}
