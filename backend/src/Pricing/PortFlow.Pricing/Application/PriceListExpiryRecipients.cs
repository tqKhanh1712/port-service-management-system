using PortFlow.Identity.Api;

namespace PortFlow.Pricing.Application;

public sealed class PriceListExpiryRecipients(IUserDirectory users)
{
    public async Task<IReadOnlyList<Guid>> ResolveAsync(Guid? creator, Guid? ownerDepartmentId, CancellationToken ct)
    {
        var recipients = new HashSet<Guid>();
        if (creator is { } owner)
            recipients.Add(owner);
        if (ownerDepartmentId is { } department)
        {
            var managers = await users.FindActiveByRoleInDepartmentAsync("SALES_MANAGER", department, ct);
            recipients.UnionWith(managers.Select(manager => manager.Id));
        }
        return recipients.ToArray();
    }
}
