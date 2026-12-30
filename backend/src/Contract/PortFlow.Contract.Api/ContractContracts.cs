using NodaTime;
using PortFlow.Shared.Domain;

namespace PortFlow.Contract.Api;
public sealed record ContractSummary(Guid Id, string Number, Guid CustomerId, string Title, string Status, LocalDate EffectiveFrom, LocalDate EffectiveTo, decimal Value, string Currency, Guid OwnerDepartmentId, bool RequiresESign, string SigningState);
public sealed record AddendumSummary(Guid Id, string Number, Guid ContractId, string Type, LocalDate EffectiveFrom, string Status, Instant? AppliedAt);
public sealed record ContractServiceDto(string ServiceCode, bool Mandatory, LocalDate? ValidFrom, Guid? SourceAddendumId);
public sealed record ContractTermsDto(Guid ContractId, LocalDate ValidFrom, LocalDate EffectiveTo, int PaymentDays, string PaymentMethod, string? PaymentNote, string? ServiceTerms, Guid? SourceAddendumId);
public sealed record ExpiringContract(Guid ContractId, string Number, Guid CustomerId, LocalDate EffectiveTo, long DaysLeft, Guid OwnerDepartmentId, Guid? SubmitterId);
public sealed record FieldChange(string Path, object? Before, object? After, IReadOnlyList<string>? Added, IReadOnlyList<string>? Removed);
public sealed record ContractVersionDiffDto(int From, int To, IReadOnlyList<FieldChange> Changes);
public partial interface IContractQuery
{
    Task<ContractSummary?> GetSummaryAsync(Guid contractId, CancellationToken ct = default);
    /// <summary>Verified activation periods clipped to the requested finite window.</summary>
    Task<IReadOnlyList<DateRange>> GetEffectivePeriodsAsync(Guid contractId, DateRange period, CancellationToken ct = default);
    Task<Guid?> GetAddendumParentAsync(Guid addendumId, CancellationToken ct = default);
    Task<Guid?> GetNotificationOwnerAsync(Guid contractId, CancellationToken ct = default);
    Task<(Guid? OwnerId, string? Number)> GetAddendumNotificationInfoAsync(Guid addendumId, CancellationToken ct = default) =>
        Task.FromResult<(Guid?, string?)>((null, null));
    Task<bool> IsActiveThroughoutAsync(Guid contractId, DateRange period, CancellationToken ct = default);
    Task<ContractSummary?> GetActiveAtAsync(Guid contractId, LocalDate? date, CancellationToken ct = default);
    Task<ContractTermsDto?> GetTermsAtAsync(Guid contractId, LocalDate? date, CancellationToken ct = default);
    Task<IReadOnlyList<ContractServiceDto>> GetServicesAtAsync(Guid contractId, LocalDate? date, CancellationToken ct = default);
    Task<IReadOnlyList<AddendumSummary>> ListAppliedAddendaAsync(Guid contractId, DateRange period, CancellationToken ct = default);
    Task<IReadOnlyList<ContractSummary>> ListByCustomerAsync(Guid customerId, int limit, CancellationToken ct = default);
    Task<IReadOnlyDictionary<string, long>> CountByStatusAsync(Guid customerId, CancellationToken ct = default);
    Task<Guid?> DepartmentOfAsync(Guid contractId, CancellationToken ct = default);
    Task<ContractVersionDiffDto> GetVersionDiffAsync(Guid contractId, int fromRevision, int toRevision, CancellationToken ct = default);
    Task<IReadOnlyList<ContractSummary>> ListExpiringAsync(LocalDate before, Guid? customerIdOrNull, CancellationToken ct = default);
}

public interface IContractLifecycleService
{
    Task<IReadOnlyList<Guid>> FindDueForActivationAsync(LocalDate today, int limit, CancellationToken ct = default);
    Task ActivateAsync(Guid contractId, LocalDate today, CancellationToken ct = default);
    Task<IReadOnlyList<Guid>> FindDueForExpiryAsync(LocalDate today, int limit, CancellationToken ct = default);
    Task ExpireAsync(Guid contractId, LocalDate today, CancellationToken ct = default);
    Task<IReadOnlyList<Guid>> FindDueAddendaAsync(LocalDate today, int limit, CancellationToken ct = default);
    Task ApplyAddendumAsync(Guid addendumId, LocalDate today, CancellationToken ct = default);
    Task<IReadOnlyList<ExpiringContract>> FindExpiringOnAsync(LocalDate targetDate, CancellationToken ct = default);
}

// F05 implements this contract-owned port; F04 requires a registered catalog for validation.
public interface IContractServiceCatalog
{
    Task<IReadOnlySet<string>> UnknownOrInactiveAsync(IReadOnlyCollection<string> codes, CancellationToken ct = default);
    Task<IReadOnlyDictionary<string, string>> NamesOfAsync(IReadOnlyCollection<string> codes, CancellationToken ct = default) => Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
}
