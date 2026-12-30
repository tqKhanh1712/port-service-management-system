using System.Text.Json;

using NodaTime;

using PortFlow.Workflow.Api;

namespace PortFlow.Pricing.Application;

public sealed record PriceListRow(
    Guid Id,
    string Code,
    string Scope,
    Guid? ScopeId,
    string ServiceType,
    string Name,
    int ListVersion,
    int RevisionNumber,
    string Currency,
    string Status,
    LocalDate ValidFrom,
    LocalDate? ValidTo,
    bool UsedInBilling,
    long Version);

public sealed record PriceLineDto(
    string ServiceCode,
    string? ServiceName,
    decimal UnitPrice,
    string Uom,
    decimal MinQty,
    string? Note);

public sealed record PriceListDetail(
    Guid Id,
    string Code,
    string Scope,
    Guid? ScopeId,
    string ServiceType,
    string Name,
    int ListVersion,
    int RevisionNumber,
    string Currency,
    string Status,
    LocalDate ValidFrom,
    LocalDate? ValidTo,
    bool UsedInBilling,
    LocalDate? BilledThrough,
    Guid? PreviousVersionId,
    Guid? SupersededById,
    Guid? SourceAddendumId,
    Guid? OwnerDepartmentId,
    string? Note,
    long Version,
    Instant CreatedAt,
    Instant? UpdatedAt,
    IReadOnlyList<PriceLineDto> Lines,
    WorkflowProgress? Workflow,
    IReadOnlyList<string> AllowedActions);

public sealed record SubmitPriceListResult(
    Guid Id,
    string Status,
    Guid WorkflowInstanceId,
    int? CurrentStepOrder,
    string? CurrentStepName,
    IReadOnlyList<Guid> AssigneeIds);

public sealed record CancelPriceListInput(string? Reason = null);

public sealed record NewVersionInput(LocalDate ValidFrom, bool CopyLines = true);

public sealed record VersionItemDto(
    Guid Id,
    string Code,
    int ListVersion,
    int RevisionNumber,
    string Status,
    LocalDate ValidFrom,
    LocalDate? ValidTo,
    Guid? PreviousVersionId,
    Guid? SupersededById,
    Guid? SourceAddendumId);

public sealed record PriceAuditDto(
    Guid Id,
    Instant At,
    string ActorName,
    string Action,
    string? Comment,
    JsonElement Snapshot,
    JsonElement? BeforeSnapshot);

public sealed record CompareSideDto(Guid Id, string Code, int ListVersion);

public sealed record CompareLineDto(
    string ServiceCode,
    string Change,
    decimal? Left,
    decimal? Right,
    decimal? DeltaPct);

public sealed record PriceComparisonDto(
    CompareSideDto Left,
    CompareSideDto Right,
    IReadOnlyList<CompareLineDto> Lines,
    IReadOnlyDictionary<string, string?[]> HeaderChanges);

public sealed record LineInput(
    string? ServiceCode,
    decimal UnitPrice,
    string? Uom,
    decimal MinQty,
    string? Note);

public sealed record CreatePriceListInput(
    string? Scope,
    Guid? ScopeId,
    string? ServiceType,
    string? Name,
    string? Currency,
    LocalDate ValidFrom,
    LocalDate? ValidTo,
    string? Note,
    IReadOnlyList<LineInput>? Lines);

public sealed record UpdatePriceListHeaderInput(
    string? Scope,
    Guid? ScopeId,
    string? ServiceType,
    string? Name,
    string? Currency,
    LocalDate ValidFrom,
    LocalDate? ValidTo,
    string? Note);

public sealed record OverlapResult(bool Ok, IReadOnlyList<string> Conflicts);
