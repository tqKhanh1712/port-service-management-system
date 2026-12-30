using NodaTime;

using PortFlow.Pricing.Api;

namespace PortFlow.Pricing.Domain;

public sealed record PriceLineSnapshot(
    string ServiceCode,
    decimal UnitPrice,
    string Uom,
    decimal MinQty);

public sealed record PriceListSnapshot(
    Guid Id,
    string Scope,
    Guid? ScopeId,
    string ServiceType,
    int ListVersion,
    string Currency,
    string Status,
    LocalDate ValidFrom,
    LocalDate? ValidTo,
    Guid? SourceAddendumId,
    IReadOnlyDictionary<string, PriceLineSnapshot> Lines);

public sealed record ResolveRequest(
    Guid ContractId,
    Guid? CustomerId,
    IReadOnlyDictionary<string, string> ServiceGroups,
    LocalDate From,
    LocalDate To,
    IReadOnlyList<PriceListSnapshot> Candidates,
    IReadOnlyList<string> Priority);

/// <summary>
/// Pure domain service resolving effective unit prices across scope priority and date segments.
/// </summary>
public sealed class PricingResolver
{
    private static readonly HashSet<string> ResolvableStatuses = ["EFFECTIVE", "SUPERSEDED", "EXPIRED"];

    public Resolution Resolve(ResolveRequest request)
    {
        var activeCandidates = request.Candidates
            .Where(c => ResolvableStatuses.Contains(c.Status))
            .Where(c => c.ValidFrom <= request.To && (c.ValidTo is null || c.ValidTo >= request.From))
            .ToList();

        var segments = new List<PriceSegment>();
        var gaps = new List<PriceGap>();

        foreach (var (serviceCode, groupCode) in request.ServiceGroups)
        {
            var byLevel = request.Priority
                .Select(scope => FilterScope(activeCandidates, scope, request.ContractId, request.CustomerId, groupCode, serviceCode))
                .ToList();

            var cuts = BuildCutPoints(request.From, request.To, byLevel);
            var rawSegments = new List<PriceSegment>();

            for (var i = 0; i < cuts.Count - 1; i++)
            {
                var segFrom = cuts[i];
                var segTo = cuts[i + 1].PlusDays(-1);
                var winner = PickWinner(byLevel, segFrom, segTo);

                if (winner is null)
                {
                    gaps.Add(new PriceGap(serviceCode, segFrom, segTo));
                }
                else
                {
                    var line = winner.Lines[serviceCode];
                    rawSegments.Add(new PriceSegment(
                        serviceCode,
                        segFrom,
                        segTo,
                        line.UnitPrice,
                        winner.Currency,
                        line.Uom,
                        line.MinQty,
                        winner.Id,
                        winner.ListVersion,
                        winner.Scope,
                        winner.SourceAddendumId));
                }
            }

            segments.AddRange(MergeAdjacent(rawSegments));
        }

        return new Resolution(segments, gaps);
    }

    private static List<PriceListSnapshot> FilterScope(
        List<PriceListSnapshot> candidates,
        string scope,
        Guid contractId,
        Guid? customerId,
        string groupCode,
        string serviceCode) =>
        candidates.Where(c =>
            c.Scope == scope
            && c.Lines.ContainsKey(serviceCode)
            && scope switch
            {
                "CONTRACT" => c.ScopeId == contractId && c.ServiceType == groupCode,
                "CUSTOMER" => customerId is not null && c.ScopeId == customerId && c.ServiceType == groupCode,
                "SERVICE_GROUP" => c.ServiceType == groupCode,
                "GLOBAL" => c.ServiceType == "*",
                _ => false,
            }).ToList();

    private static List<LocalDate> BuildCutPoints(
        LocalDate from,
        LocalDate to,
        List<List<PriceListSnapshot>> byLevel)
    {
        var endExclusive = to.PlusDays(1);
        var points = new SortedSet<LocalDate> { from, endExclusive };

        foreach (var list in byLevel.SelectMany(l => l))
        {
            if (list.ValidFrom > from && list.ValidFrom <= to)
                points.Add(list.ValidFrom);

            if (list.ValidTo is not null)
            {
                var afterEnd = list.ValidTo.Value.PlusDays(1);
                if (afterEnd > from && afterEnd <= to)
                    points.Add(afterEnd);
            }
        }

        return points.ToList();
    }

    private static PriceListSnapshot? PickWinner(
        List<List<PriceListSnapshot>> byLevel,
        LocalDate segFrom,
        LocalDate segTo)
    {
        foreach (var level in byLevel)
        {
            var matches = level
                .Where(pl => pl.ValidFrom <= segFrom && (pl.ValidTo is null || pl.ValidTo >= segTo))
                .ToList();

            if (matches.Count > 1)
                throw new InvalidOperationException($"Overlapping price lists in same scope {matches[0].Scope} for [{segFrom}..{segTo}].");

            if (matches.Count == 1)
                return matches[0];
        }

        return null;
    }

    private static IEnumerable<PriceSegment> MergeAdjacent(List<PriceSegment> raw)
    {
        if (raw.Count == 0)
            yield break;

        var current = raw[0];
        for (var i = 1; i < raw.Count; i++)
        {
            var next = raw[i];
            if (current.PriceListId == next.PriceListId && current.To.PlusDays(1) == next.From)
            {
                current = current with { To = next.To };
            }
            else
            {
                yield return current;
                current = next;
            }
        }
        yield return current;
    }
}
