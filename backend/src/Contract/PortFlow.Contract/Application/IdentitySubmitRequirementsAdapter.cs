using PortFlow.Identity.Api;

namespace PortFlow.Contract.Application;

internal sealed class IdentitySubmitRequirementsAdapter(IDocumentSubmitRequirementsQuery query) : ISubmitRequirementsSource
{
    public async Task<SubmitRequirements?> OverrideAsync(string documentType, CancellationToken ct)
    {
        var rules = await query.GetOverrideAsync(documentType, ct);
        return rules is null ? null : new(rules.RequireAttachment, rules.RequiredFields);
    }
}