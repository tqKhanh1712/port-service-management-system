using System.Text.Json;

using PortFlow.Identity.Api;
using PortFlow.Shared.Domain;

namespace PortFlow.Identity.Application;

public sealed class DocumentSubmitRequirementsQuery(DocumentTypeService types) : IDocumentSubmitRequirementsQuery
{
    public async Task<DocumentSubmitRequirements?> GetOverrideAsync(string documentType, CancellationToken ct = default)
    {
        var type = await types.FindAsync(documentType, ct);
        try
        {
            using var doc = JsonDocument.Parse(type.SubmitRequirements);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new JsonException("Requirements must be an object");
            if (!root.EnumerateObject().Any()) return null;
            if (root.EnumerateObject().Any(p => p.Name is not ("requireAttachment" or "requiredFields"))) throw new JsonException("Unknown submit requirement property");
            var attachment = root.GetProperty("requireAttachment").GetBoolean();
            var fields = root.GetProperty("requiredFields");
            if (fields.ValueKind != JsonValueKind.Array || fields.EnumerateArray().Any(f => f.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(f.GetString()))) throw new JsonException("requiredFields must be an array of field names");
            return new(attachment, fields.EnumerateArray().Select(f => f.GetString()!).ToArray());
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        { throw new DomainException(SysErrorCode.SYS_VALIDATION, "Invalid DocumentType submit requirements: " + ex.Message); }
    }
}