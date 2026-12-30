using System.Text.Json;

using Microsoft.Extensions.DependencyInjection;

using PortFlow.Contract.Domain;
using PortFlow.Identity.Api;
using PortFlow.Shared.Config;
using PortFlow.Shared.Domain;
namespace PortFlow.Contract.Application;

// Adapt to the agreed F01 public query when it is available. Null explicitly means no override.
internal sealed record SubmitRequirements(bool RequireAttachment, IReadOnlyList<string> RequiredFields);
internal interface ISubmitRequirementsSource
{
    Task<SubmitRequirements?> OverrideAsync(string documentType, CancellationToken ct);
}
internal sealed record ResolvedSubmission(bool RequiresESign, bool IsDefault, SubmitRequirements Rules)
{
    internal string Snapshot(int revision) => JsonSerializer.Serialize(new { schemaVersion = 1, revision, requiresESign = RequiresESign, isDefault = IsDefault, rules = Rules }, JsonConfig.Options);
}
public sealed class ContractSubmissionPolicy(IServiceProvider services, IDocumentTypeQuery types)
{
    internal async Task<ResolvedSubmission> ResolveAsync(string type, CancellationToken ct)
    {
        var info = await types.GetAsync(type, ct);
        if (!info.Active) throw Invalid("Document type is inactive");
        var source = services.GetService<ISubmitRequirementsSource>() ?? throw Invalid("F01 submit requirements query adapter is required; absence of configuration cannot be assumed");
        var rules = await source.OverrideAsync(type, ct);
        if (rules is not null && rules.RequiredFields is null) throw Invalid("Submit requiredFields configuration is missing");
        return new(info.RequiresESign, rules is null, rules ?? new(false, []));
    }
    internal static void Validate(ResolvedSubmission config, int attachments, IReadOnlyDictionary<string, bool> fields)
    {
        if (config.Rules.RequireAttachment && attachments == 0) throw new DomainException(ContractErrorCode.CTR_ATTACHMENT_REQUIRED, "A file is required by DocumentType configuration");
        if (config.Rules.RequiredFields is null) throw Invalid("Submit requiredFields configuration is missing");
        foreach (var field in config.Rules.RequiredFields)
        {
            if (string.IsNullOrWhiteSpace(field)) throw Invalid("Submit requiredFields contains an empty field name");
            if (!fields.TryGetValue(field, out var present)) throw Invalid($"Unsupported submit requirement field: {field}");
            if (!present) throw new DomainException(ContractErrorCode.CTR_REQUIRED_CONTENT_MISSING, $"Required content is missing: {field}");
        }
    }
    internal static IReadOnlyDictionary<string, bool> Fields(Domain.Contract c) => new Dictionary<string, bool>(StringComparer.Ordinal)
    {
        ["customerId"] = c.CustomerId != Guid.Empty,
        ["title"] = !string.IsNullOrWhiteSpace(c.Title),
        ["effectiveFrom"] = true,
        ["effectiveTo"] = true,
        ["value"] = true,
        ["currency"] = !string.IsNullOrWhiteSpace(c.Currency),
        ["paymentTerms"] = true,
        ["serviceTerms"] = !string.IsNullOrWhiteSpace(c.ServiceTerms),
        ["services"] = c.Services.Count > 0
    };
    internal static IReadOnlyDictionary<string, bool> Fields(Addendum a) => new Dictionary<string, bool>(StringComparer.Ordinal)
    { ["type"] = true, ["effectiveFrom"] = true, ["changes"] = !string.IsNullOrWhiteSpace(a.ChangesJson) };
    internal static ResolvedSubmission Read(string? snapshot)
    {
        if (snapshot is null) throw Invalid("Submitted addendum configuration snapshot is missing");
        try
        {
            using var document = JsonDocument.Parse(snapshot); var root = document.RootElement;
            return new(root.GetProperty("requiresESign").GetBoolean(), root.GetProperty("isDefault").GetBoolean(), root.GetProperty("rules").Deserialize<SubmitRequirements>(JsonConfig.Options) ?? throw Invalid("Invalid rules snapshot"));
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { throw Invalid("Submitted configuration snapshot is unreadable"); }
    }
    private static DomainException Invalid(string message) => new(ContractErrorCode.CTR_INVALID_STATE, message);
}