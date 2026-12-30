using PortFlow.ESign.Api;
using PortFlow.ESign.Domain;

namespace PortFlow.ESign.Application;

public sealed class SigningHandlers(IEnumerable<ISignableDocumentHandler> handlers, IEnumerable<IDocumentRenderer> renderers)
{
    private readonly Dictionary<string, ISignableDocumentHandler> handlers = handlers.ToDictionary(h => h.DocumentType);
    private readonly Dictionary<string, IDocumentRenderer> renderers = renderers.ToDictionary(h => h.DocumentType);
    public ISignableDocumentHandler Get(string type) => handlers.GetValueOrDefault(type)
        ?? throw SigningRules.Error("SIG_DOCUMENT_TYPE_UNSUPPORTED", System.Net.HttpStatusCode.UnprocessableEntity);
    public IDocumentRenderer Renderer(string type) => renderers.GetValueOrDefault(type)
        ?? throw SigningRules.Error("SIG_RENDERER_UNAVAILABLE", System.Net.HttpStatusCode.ServiceUnavailable);
    public void Validate(IEnumerable<string>? requiredDocumentTypes = null)
    {
        // PDF-only renderers (for example ADDENDUM) do not opt a document into signing.
        if (handlers.Keys.Any(type => !renderers.ContainsKey(type)))
            throw new InvalidOperationException("Every signing handler requires exactly one matching document renderer");
        foreach (var type in requiredDocumentTypes ?? [])
            if (!handlers.ContainsKey(type)) throw new InvalidOperationException($"Missing signing handler/renderer for configured document type {type}");
    }
}
