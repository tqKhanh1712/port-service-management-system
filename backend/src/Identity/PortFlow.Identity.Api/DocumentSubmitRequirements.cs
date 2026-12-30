namespace PortFlow.Identity.Api;

// Null is an explicit owner response: the stored configuration has no override.
public sealed record DocumentSubmitRequirements(bool RequireAttachment, IReadOnlyList<string> RequiredFields);
public interface IDocumentSubmitRequirementsQuery
{
    Task<DocumentSubmitRequirements?> GetOverrideAsync(string documentType, CancellationToken ct = default);
}