using System.Net;
using PortFlow.Shared.Domain;

namespace PortFlow.Audit;

public static class AuditErrors
{
    public static readonly ErrorCode RangeTooLarge = new("AUD_RANGE_TOO_LARGE", HttpStatusCode.UnprocessableContent, "Audit range must not exceed 31 days");
    public static readonly ErrorCode InvalidRange = new("AUD_RANGE_INVALID", HttpStatusCode.UnprocessableContent, "Audit range is invalid");
    public static readonly ErrorCode ExportScopeRequired = new("AUD_EXPORT_SCOPE_REQUIRED", HttpStatusCode.UnprocessableContent, "Specify a root or a complete date range");

    public static DomainException Exception(ErrorCode code, string? detail = null) => new(code, detail ?? code.Title);
}
