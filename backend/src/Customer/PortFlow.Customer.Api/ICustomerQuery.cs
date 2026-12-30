using NodaTime;

namespace PortFlow.Customer.Api;

/// <summary>Internal module contract. Callers must authorize their own operation before using these lookups.</summary>
public partial interface ICustomerQuery
{
    Task<bool> ExistsAsync(Guid customerId, CancellationToken ct = default);
    Task<bool> IsActiveAsync(Guid customerId, CancellationToken ct = default);
    Task<CustomerSummary?> GetSummaryAsync(Guid customerId, CancellationToken ct = default);
    Task<IReadOnlyDictionary<Guid, CustomerSummary>> GetSummariesAsync(IEnumerable<Guid> ids, CancellationToken ct = default);

    /// <summary>Call inside the contract create/submit transaction. Holds a shared row lock until commit,
    /// so suspension cannot race the guarded contract write. Does not apply to billing existing contracts.</summary>
    Task EnsureCanSignNewContractAsync(Guid customerId, CancellationToken ct = default);
}

public sealed record CustomerSummary(Guid Id, string Code, string Name, string TaxCode, string Status,
    Guid OwnerDepartmentId, string? Address = null, string? RepresentativeName = null,
    string? RepresentativePosition = null)
{
    public bool Active => Status == "ACTIVE";
}

public sealed record CustomerRepresentative(string? FullName, string? Position);
public sealed record CustomerContact(string? Name, string? Email, string? Phone, string? Role, bool Primary);
public sealed record CustomerSnapshot(Guid Id, string Code, string Name, string TaxCode, string? Address,
    CustomerRepresentative Representative, IReadOnlyList<CustomerContact> Contacts, string Status,
    string? StatusReason, Guid OwnerDepartmentId, long Version, Instant CreatedAt, Guid CreatedBy,
    Instant UpdatedAt, Guid UpdatedBy);
