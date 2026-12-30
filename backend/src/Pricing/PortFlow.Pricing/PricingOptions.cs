namespace PortFlow.Pricing;

public sealed class PricingOptions
{
    public static readonly IReadOnlySet<string> AllScopes =
        new HashSet<string>(["CONTRACT", "CUSTOMER", "SERVICE_GROUP", "GLOBAL"], StringComparer.Ordinal);

    public IReadOnlyList<string> Priority { get; set; } =
        ["CONTRACT", "CUSTOMER", "SERVICE_GROUP", "GLOBAL"];

    public bool EnableBuiltInExpiryReminderJob { get; set; } = true;

    public static bool IsValidPriority(IReadOnlyCollection<string>? priority) =>
        priority is not null
        && priority.Count == 4
        && priority.ToHashSet(StringComparer.Ordinal).SetEquals(AllScopes);
}
