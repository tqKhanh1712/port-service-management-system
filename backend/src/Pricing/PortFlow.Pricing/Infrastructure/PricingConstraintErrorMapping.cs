using PortFlow.Pricing.Domain;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Persistence;

namespace PortFlow.Pricing.Infrastructure;

public sealed class PricingConstraintErrorMapping : IConstraintErrorMapping
{
    public IReadOnlyDictionary<string, IErrorCode> Mappings { get; } = new Dictionary<string, IErrorCode>
    {
        ["service_group_code_key"] = PricingErrorCode.ServiceCodeDuplicate,
        ["service_code_key"] = PricingErrorCode.ServiceCodeDuplicate,
        ["ex_pl_overlap"] = PricingErrorCode.Overlap,
        ["uq_pl_version"] = PricingErrorCode.VersionConflict,
        ["uq_pl_one_pending"] = PricingErrorCode.VersionConflict,
        ["uq_pll_service"] = PricingErrorCode.DuplicateLine,
        ["ck_pl_range"] = PricingErrorCode.InvalidRange,
        ["ck_pl_scope"] = PricingErrorCode.ScopeInvalid,
        ["ck_pl_global"] = PricingErrorCode.ScopeInvalid,
    };
}
