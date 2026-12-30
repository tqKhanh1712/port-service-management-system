using NodaTime;

namespace PortFlow.Pricing.Api;

public sealed record ServiceGroup(Guid Id, string Code, string Name, bool Active);

public sealed record ServiceItem(
    Guid Id,
    string Code,
    string Name,
    string GroupCode,
    string Uom,
    decimal DefaultTaxRate,
    bool MandatoryDefault,
    bool Active);

/// <summary>
/// Public read-only catalog contract shared with Contract, Volume, and Billing modules.
/// </summary>
public interface IServiceCatalogQuery
{
    Task<IReadOnlyList<ServiceItem>> ServicesAsync(
        string? groupCode = null,
        bool? active = null,
        string? q = null,
        CancellationToken ct = default);

    Task<ServiceItem?> ByCodeAsync(string code, CancellationToken ct = default);

    Task<IReadOnlyDictionary<string, ServiceItem>> ByCodesAsync(
        IReadOnlyCollection<string> codes,
        CancellationToken ct = default);

    Task<string> UomOfAsync(string code, CancellationToken ct = default);

    Task<IReadOnlyList<ServiceItem>> MandatoryServicesAsync(CancellationToken ct = default);
}

public interface IServiceReferenceRegistry
{
    Task MarkReferencedAsync(
        IReadOnlyCollection<string> serviceCodes,
        string documentType,
        Guid documentId,
        CancellationToken ct = default);
}

public sealed record PriceSegment(
    string ServiceCode,
    LocalDate From,
    LocalDate To,
    decimal UnitPrice,
    string Currency,
    string Uom,
    decimal MinQty,
    Guid PriceListId,
    int PriceListVersion,
    string Scope,
    Guid? SourceAddendumId);

public sealed record PriceGap(string ServiceCode, LocalDate From, LocalDate To);

public sealed record Resolution(IReadOnlyList<PriceSegment> Segments, IReadOnlyList<PriceGap> Gaps);

/// <summary>
/// Public price resolution and usage-marking contract for Billing and preview queries.
/// </summary>
public interface IPricingResolver
{
    Task<Resolution> ResolveAsync(
        Guid contractId,
        IReadOnlyList<string> serviceCodes,
        LocalDate from,
        LocalDate to,
        CancellationToken ct = default);

    Task MarkUsedAsync(Guid priceListId, LocalDate billedThrough, CancellationToken ct = default);

    Task MarkUsedAsync(
        IReadOnlyCollection<Guid> priceListIds,
        LocalDate billedThrough,
        CancellationToken ct = default);
}

public sealed record PriceReference(
    Guid Id,
    string Code,
    string Scope,
    Guid? ScopeId,
    string ServiceType,
    int ListVersion,
    string Status,
    LocalDate ValidFrom,
    LocalDate? ValidTo,
    string Currency,
    Guid? SourceAddendumId);

public sealed record ExpiringPriceListCursor(LocalDate ValidTo, Guid Id);

public sealed record ExpiringPriceListItem(
    Guid Id,
    string Code,
    string Name,
    string Scope,
    Guid? ScopeId,
    LocalDate ValidTo,
    Guid? OwnerId,
    Guid? OwnerDepartmentId);

public sealed record ExpiringPriceListPage(
    IReadOnlyList<ExpiringPriceListItem> Items,
    ExpiringPriceListCursor? NextCursor,
    bool HasMore);

public interface IPriceListReadApi
{
    Task<IReadOnlyList<PriceReference>> HistoryAsync(
        string scope,
        Guid? scopeId,
        string serviceType,
        CancellationToken ct = default);

    Task<ExpiringPriceListPage> GetExpiringPriceListsAsync(
        LocalDate fromDate,
        LocalDate toDate,
        ExpiringPriceListCursor? cursor = null,
        int limit = 100,
        CancellationToken ct = default);
}

public interface IPriceListLifecycleApi
{
    Task<bool> PublishExpiringSoonAsync(
        Guid priceListId,
        CancellationToken ct = default);
}

public sealed record BillablePriceSnapshot(PriceSegment Price, string ServiceName, decimal TaxRate);

public sealed record BillingPriceWindow(string ServiceCode, LocalDate From, LocalDate To);

/// <summary>
/// Atomic billing snapshot port: resolves prices, locks source price lists in UUID order,
/// marks <c>usedInBilling</c> and <c>billedThrough</c>, and records immutable usage evidence in the caller's transaction.
/// </summary>
public interface IPricingSnapshotService
{
    Task<IReadOnlyList<BillablePriceSnapshot>> PreviewAsync(
        Guid contractId, IReadOnlyList<BillingPriceWindow> windows, CancellationToken ct = default);

    Task<IReadOnlyList<BillablePriceSnapshot>> CaptureAsync(
        Guid billingDocumentId, Guid contractId, IReadOnlyList<BillingPriceWindow> windows,
        LocalDate from, LocalDate to, CancellationToken ct = default);

    Task<IReadOnlyList<BillablePriceSnapshot>> CaptureAsync(
        Guid billingDocumentId,
        Guid contractId,
        IReadOnlyList<string> serviceCodes,
        LocalDate from,
        LocalDate to,
        CancellationToken ct = default);
}
