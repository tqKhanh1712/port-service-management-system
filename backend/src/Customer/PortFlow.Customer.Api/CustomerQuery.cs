namespace PortFlow.Customer.Api;

public sealed record CustomerTarget(Guid Id, string Code, string Name, string Status, Guid OwnerDepartmentId);

public partial interface ICustomerQuery
{
    Task<IReadOnlyList<CustomerTarget>> SearchAsync(string? q, Guid? department, CancellationToken ct = default);

    Task<CustomerTarget?> FindAsync(Guid id, CancellationToken ct = default);
}
