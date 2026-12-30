using System.Globalization;

using NodaTime;
using NodaTime.Text;

using PortFlow.Pricing;
using PortFlow.Pricing.Domain;

namespace PortFlow.Tests.Pricing;

public sealed class GoldenResolverTests
{
    private static readonly Guid Contract = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly Guid Customer = Guid.Parse("00000000-0000-0000-0000-000000000002");
    private static readonly IReadOnlyList<string> DefaultPriority = ["CONTRACT", "CUSTOMER", "SERVICE_GROUP", "GLOBAL"];

    private static readonly Dictionary<string, string> Groups = new()
    {
        ["STORAGE"] = "STORAGE",
        ["LIFT"] = "HANDLING",
        ["TRUCK"] = "TRUCKING",
        ["OTHER"] = "STORAGE",
    };

    private static LocalDate Date(string value) => LocalDatePattern.Iso.Parse(value).Value;

    private static PriceListSnapshot P(
        string scope,
        decimal price,
        string code = "STORAGE",
        string from = "2026-01-01",
        string? to = null,
        int version = 1,
        string status = "EFFECTIVE") =>
        new(
            Guid.NewGuid(),
            scope,
            scope == "CONTRACT" ? Contract : scope == "CUSTOMER" ? Customer : null,
            scope == "GLOBAL" ? "*" : Groups[code],
            version,
            "VND",
            status,
            Date(from),
            to is null ? null : Date(to),
            null,
            new Dictionary<string, PriceLineSnapshot>
            {
                [code] = new(code, price, "SET", 0),
            });

    public static IEnumerable<object[]> Cases() =>
        Enumerable.Range(1, 15).Select(n => new object[] { $"R{n:00}" });

    [Theory]
    [MemberData(nameof(Cases))]
    public void MatchesF05GoldenCsv(string id)
    {
        PriceListSnapshot[] candidates = id switch
        {
            "R01" => [P("GLOBAL", 120000)],
            "R02" => [P("CONTRACT", 90000), P("CUSTOMER", 100000), P("GLOBAL", 120000)],
            "R03" => [P("CONTRACT", 90000, code: "OTHER"), P("CUSTOMER", 100000)],
            "R04" => [P("CONTRACT", 90000, to: "2026-10-14", status: "SUPERSEDED"), P("CONTRACT", 80000, from: "2026-10-15", version: 2)],
            "R05" => [P("CONTRACT", 90000, from: "2026-10-10"), P("CUSTOMER", 100000)],
            "R06" => [P("SERVICE_GROUP", 420000, code: "LIFT", to: "2026-10-20"), P("GLOBAL", 450000, code: "LIFT")],
            "R07" => [P("CONTRACT", 90000, from: "2026-10-05")],
            "R08" => [],
            "R09" => [P("CONTRACT", 90000, to: "2026-10-14", status: "SUPERSEDED"), P("CONTRACT", 80000, from: "2026-10-15", version: 2)],
            "R10" => [P("CONTRACT", 1, status: "DRAFT"), P("CONTRACT", 2, status: "SUBMITTED"), P("CONTRACT", 3, status: "APPROVED"), P("CUSTOMER", 100000)],
            "R11" => [P("CONTRACT", 90000), P("SERVICE_GROUP", 1, to: "2026-10-14"), P("SERVICE_GROUP", 2, from: "2026-10-15", version: 2)],
            "R12" => [P("CONTRACT", 90000, to: "2026-10-30", status: "SUPERSEDED"), P("CONTRACT", 80000, from: "2026-10-31", version: 2)],
            "R13" => [P("CONTRACT", 90000, from: "2025-01-01")],
            "R14" => [P("CONTRACT", 90000), P("CONTRACT", 80000)],
            "R15" =>
            [
                P("CONTRACT", 90000, to: "2026-10-14", status: "SUPERSEDED"),
                P("CONTRACT", 80000, from: "2026-10-15", version: 2),
                P("CUSTOMER", 100000),
                P("GLOBAL", 120000),
                P("SERVICE_GROUP", 420000, code: "LIFT", from: "2026-10-01", to: "2026-10-20"),
                P("GLOBAL", 450000, code: "LIFT"),
                P("GLOBAL", 1800000, code: "TRUCK"),
            ],
            _ => throw new ArgumentOutOfRangeException(nameof(id)),
        };

        var expected = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Pricing", "Golden", "resolver-expected.csv"))
            .Skip(1)
            .Select(l => l.Split(','))
            .Where(r => r[0] == id)
            .ToArray();

        var codes = id == "R14" ? new[] { "STORAGE" } : expected.Select(r => r[2]).Distinct().ToArray();
        var services = codes.ToDictionary(code => code, code => Groups[code]);
        var from = id == "R09" ? Date("2026-09-01") : id == "R12" ? Date("2026-10-31") : Date("2026-10-01");
        var to = id == "R09" ? Date("2026-09-30") : Date("2026-10-31");

        var resolver = new PricingResolver();
        var req = new ResolveRequest(Contract, Customer, services, from, to, candidates, DefaultPriority);

        if (id == "R14")
        {
            Assert.Throws<InvalidOperationException>(() => resolver.Resolve(req));
            return;
        }

        var result = resolver.Resolve(req);
        var actual = result.Segments
            .Select(s => $"PRICE,{s.ServiceCode},{s.From:yyyy-MM-dd},{s.To:yyyy-MM-dd},{s.UnitPrice.ToString(CultureInfo.InvariantCulture)},{s.Scope},{s.PriceListVersion}")
            .Concat(result.Gaps.Select(g => $"GAP,{g.ServiceCode},{g.From:yyyy-MM-dd},{g.To:yyyy-MM-dd},,,"))
            .Order()
            .ToArray();

        Assert.Equal(expected.Select(r => string.Join(',', r.Skip(1))).Order().ToArray(), actual);
    }

    [Fact]
    public void PriorityCanBeConfiguredButCannotOmitOrDuplicateScopes()
    {
        var customPriority = new[] { "CUSTOMER", "CONTRACT", "SERVICE_GROUP", "GLOBAL" };
        Assert.True(PricingOptions.IsValidPriority(customPriority));

        var candidates = new[] { P("CONTRACT", 90000), P("CUSTOMER", 100000) };
        var services = new Dictionary<string, string> { ["STORAGE"] = "STORAGE" };
        var result = new PricingResolver().Resolve(
            new ResolveRequest(Contract, Customer, services, Date("2026-10-01"), Date("2026-10-31"), candidates, customPriority));

        var seg = Assert.Single(result.Segments);
        Assert.Equal("CUSTOMER", seg.Scope);
        Assert.Equal(100000, seg.UnitPrice);

        Assert.False(PricingOptions.IsValidPriority(["CONTRACT", "CUSTOMER", "GLOBAL"]));
        Assert.False(PricingOptions.IsValidPriority(["CONTRACT", "CONTRACT", "SERVICE_GROUP", "GLOBAL"]));
    }
}
