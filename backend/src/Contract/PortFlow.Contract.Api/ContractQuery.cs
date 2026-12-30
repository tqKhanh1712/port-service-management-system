using NodaTime;

namespace PortFlow.Contract.Api;

public sealed record ContractService(string ServiceCode, bool Mandatory);

public sealed class ContractTarget
{
    public Guid Id { get; set; }
    public string Number { get; set; } = "";
    public string Title { get; set; } = "";
    public Guid CustomerId { get; set; }
    public string Status { get; set; } = "";
    public LocalDate EffectiveFrom { get; set; }
    public LocalDate EffectiveTo { get; set; }
    public Guid OwnerDepartmentId { get; set; }
    public string? CustomerName { get; set; }
    public IReadOnlyList<ContractService> Services { get; set; } = [];
}

public partial interface IContractQuery
{
    Task<IReadOnlyList<ContractTarget>> SearchAsync(string? q, Guid? department, CancellationToken ct = default);

    Task<ContractTarget?> FindAsync(Guid id, CancellationToken ct = default);

    Task<ContractTarget?> TermsAtAsync(Guid id, LocalDate at, CancellationToken ct = default);
}
