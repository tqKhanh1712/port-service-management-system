using System.Net;

using PortFlow.Shared.Domain;

namespace PortFlow.Pricing.Domain;

public static class PriceListTransitions
{
    public static readonly IReadOnlyDictionary<string, string[]> Allowed = new Dictionary<string, string[]>
    {
        ["DRAFT"] = ["SUBMITTED", "CANCELLED"],
        ["SUBMITTED"] = ["DRAFT", "APPROVED", "EFFECTIVE", "REJECTED"],
        ["APPROVED"] = ["EFFECTIVE"],
        ["EFFECTIVE"] = ["SUPERSEDED", "EXPIRED"],
        ["REJECTED"] = ["DRAFT"],
        ["SUPERSEDED"] = [],
        ["EXPIRED"] = [],
        ["CANCELLED"] = [],
    };

    public static void Ensure(string from, string to, bool approvedAddendum = false)
    {
        if (approvedAddendum && from == "DRAFT" && to is "APPROVED" or "EFFECTIVE")
            return;

        if (!Allowed.TryGetValue(from, out var targets) || !targets.Contains(to))
            throw new DomainException(PricingErrorCode.InvalidTransition, $"Không thể chuyển trạng thái từ '{from}' sang '{to}'.");
    }
}
