using NodaTime;

using PortFlow.Pricing.Domain;

namespace PortFlow.Tests.Pricing;

public sealed class PricingResolverTests
{
    private static readonly Guid ContractId = Guid.Parse("0192f0d0-0000-7000-8000-000000009001");
    private static readonly Guid CustomerId = Guid.Parse("0192f0b0-0000-7000-8000-000000000001");
    private static readonly IReadOnlyList<string> DefaultPriority = ["CONTRACT", "CUSTOMER", "SERVICE_GROUP", "GLOBAL"];

    private static LocalDate D(int y, int m, int d) => new(y, m, d);

    private static PriceListSnapshot MakeList(
        Guid id,
        string scope,
        Guid? scopeId,
        string serviceType,
        string status,
        LocalDate from,
        LocalDate? to,
        params (string Code, decimal Price, string Uom)[] lines) =>
        new(
            id,
            scope,
            scopeId,
            serviceType,
            ListVersion: 1,
            Currency: "VND",
            Status: status,
            ValidFrom: from,
            ValidTo: to,
            SourceAddendumId: null,
            Lines: lines.ToDictionary(x => x.Code, x => new PriceLineSnapshot(x.Code, x.Price, x.Uom, 0)));

    [Fact]
    public void R01_GlobalOnly_ReturnsFullMonthSegment()
    {
        var globalId = Guid.NewGuid();
        var candidates = new[]
        {
            MakeList(globalId, "GLOBAL", null, "*", "EFFECTIVE", D(2026, 1, 1), null, ("STO-CONT-DAY", 120_000, "CONT_DAY")),
        };

        var result = new PricingResolver().Resolve(new ResolveRequest(
            ContractId,
            CustomerId,
            new Dictionary<string, string> { ["STO-CONT-DAY"] = "STORAGE" },
            D(2026, 10, 1),
            D(2026, 10, 31),
            candidates,
            DefaultPriority));

        Assert.Empty(result.Gaps);
        var seg = Assert.Single(result.Segments);
        Assert.Equal(120_000, seg.UnitPrice);
        Assert.Equal("GLOBAL", seg.Scope);
        Assert.Equal(D(2026, 10, 1), seg.From);
        Assert.Equal(D(2026, 10, 31), seg.To);
    }

    [Fact]
    public void R02_R03_LineLevelFallback_ContractWinsWherePresentElseCustomer()
    {
        var gId = Guid.NewGuid();
        var cId = Guid.NewGuid();
        var kId = Guid.NewGuid();
        var candidates = new[]
        {
            MakeList(gId, "GLOBAL", null, "*", "EFFECTIVE", D(2026, 1, 1), null,
                ("STO-CONT-DAY", 120_000, "CONT_DAY"), ("LIFT-CONT20", 450_000, "CONT20")),
            MakeList(cId, "CUSTOMER", CustomerId, "CONT_HANDLING", "EFFECTIVE", D(2026, 1, 1), null,
                ("LIFT-CONT20", 400_000, "CONT20")),
            MakeList(kId, "CONTRACT", ContractId, "STORAGE", "EFFECTIVE", D(2026, 1, 1), null,
                ("STO-CONT-DAY", 90_000, "CONT_DAY")),
        };

        var result = new PricingResolver().Resolve(new ResolveRequest(
            ContractId,
            CustomerId,
            new Dictionary<string, string>
            {
                ["STO-CONT-DAY"] = "STORAGE",
                ["LIFT-CONT20"] = "CONT_HANDLING",
            },
            D(2026, 10, 1),
            D(2026, 10, 31),
            candidates,
            DefaultPriority));

        Assert.Empty(result.Gaps);
        Assert.Equal(2, result.Segments.Count);
        Assert.Contains(result.Segments, s => s.ServiceCode == "STO-CONT-DAY" && s.UnitPrice == 90_000 && s.Scope == "CONTRACT");
        Assert.Contains(result.Segments, s => s.ServiceCode == "LIFT-CONT20" && s.UnitPrice == 400_000 && s.Scope == "CUSTOMER");
    }

    [Fact]
    public void R04_R09_MidPeriodChange_IncludesSupersededForPastDays()
    {
        var k1 = Guid.NewGuid();
        var k2 = Guid.NewGuid();
        var candidates = new[]
        {
            MakeList(k1, "CONTRACT", ContractId, "STORAGE", "SUPERSEDED", D(2026, 3, 1), D(2026, 10, 14),
                ("STO-CONT-DAY", 90_000, "CONT_DAY")),
            MakeList(k2, "CONTRACT", ContractId, "STORAGE", "EFFECTIVE", D(2026, 10, 15), null,
                ("STO-CONT-DAY", 80_000, "CONT_DAY")),
        };

        var result = new PricingResolver().Resolve(new ResolveRequest(
            ContractId,
            CustomerId,
            new Dictionary<string, string> { ["STO-CONT-DAY"] = "STORAGE" },
            D(2026, 10, 1),
            D(2026, 10, 31),
            candidates,
            DefaultPriority));

        Assert.Empty(result.Gaps);
        Assert.Equal(2, result.Segments.Count);
        Assert.Equal((D(2026, 10, 1), D(2026, 10, 14), 90_000m), (result.Segments[0].From, result.Segments[0].To, result.Segments[0].UnitPrice));
        Assert.Equal((D(2026, 10, 15), D(2026, 10, 31), 80_000m), (result.Segments[1].From, result.Segments[1].To, result.Segments[1].UnitPrice));
    }

    [Fact]
    public void R07_R10_IgnoresDraftAndApproved_ReturnsGapWhenMissing()
    {
        var kFutureApproved = Guid.NewGuid();
        var kDraft = Guid.NewGuid();
        var kEffective = Guid.NewGuid();
        var candidates = new[]
        {
            MakeList(kDraft, "CONTRACT", ContractId, "STORAGE", "DRAFT", D(2026, 10, 1), null, ("STO-CONT-DAY", 50_000, "CONT_DAY")),
            MakeList(kFutureApproved, "CONTRACT", ContractId, "STORAGE", "APPROVED", D(2026, 10, 1), null, ("STO-CONT-DAY", 60_000, "CONT_DAY")),
            MakeList(kEffective, "CONTRACT", ContractId, "STORAGE", "EFFECTIVE", D(2026, 10, 5), null, ("STO-CONT-DAY", 90_000, "CONT_DAY")),
        };

        var result = new PricingResolver().Resolve(new ResolveRequest(
            ContractId,
            CustomerId,
            new Dictionary<string, string> { ["STO-CONT-DAY"] = "STORAGE" },
            D(2026, 10, 1),
            D(2026, 10, 31),
            candidates,
            DefaultPriority));

        var gap = Assert.Single(result.Gaps);
        Assert.Equal(D(2026, 10, 1), gap.From);
        Assert.Equal(D(2026, 10, 4), gap.To);
        var seg = Assert.Single(result.Segments);
        Assert.Equal(90_000, seg.UnitPrice);
        Assert.Equal(D(2026, 10, 5), seg.From);
    }

    [Fact]
    public void R11_MergesAdjacentSegmentsFromSameWinner()
    {
        var kId = Guid.NewGuid();
        var sg1 = Guid.NewGuid();
        var sg2 = Guid.NewGuid();
        var candidates = new[]
        {
            MakeList(kId, "CONTRACT", ContractId, "STORAGE", "EFFECTIVE", D(2026, 10, 1), D(2026, 10, 31),
                ("STO-CONT-DAY", 90_000, "CONT_DAY")),
            MakeList(sg1, "SERVICE_GROUP", Guid.NewGuid(), "STORAGE", "SUPERSEDED", D(2026, 10, 1), D(2026, 10, 15),
                ("STO-CONT-DAY", 110_000, "CONT_DAY")),
            MakeList(sg2, "SERVICE_GROUP", Guid.NewGuid(), "STORAGE", "EFFECTIVE", D(2026, 10, 16), D(2026, 10, 31),
                ("STO-CONT-DAY", 115_000, "CONT_DAY")),
        };

        var result = new PricingResolver().Resolve(new ResolveRequest(
            ContractId,
            CustomerId,
            new Dictionary<string, string> { ["STO-CONT-DAY"] = "STORAGE" },
            D(2026, 10, 1),
            D(2026, 10, 31),
            candidates,
            DefaultPriority));

        var seg = Assert.Single(result.Segments);
        Assert.Equal(D(2026, 10, 1), seg.From);
        Assert.Equal(D(2026, 10, 31), seg.To);
        Assert.Equal(kId, seg.PriceListId);
    }

    [Fact]
    public void R14_OverlappingListsInSameScope_ThrowsInvalidOperationException()
    {
        var k1 = Guid.NewGuid();
        var k2 = Guid.NewGuid();
        var candidates = new[]
        {
            MakeList(k1, "CONTRACT", ContractId, "STORAGE", "EFFECTIVE", D(2026, 10, 1), null, ("STO-CONT-DAY", 90_000, "CONT_DAY")),
            MakeList(k2, "CONTRACT", ContractId, "STORAGE", "EFFECTIVE", D(2026, 10, 10), null, ("STO-CONT-DAY", 85_000, "CONT_DAY")),
        };

        Assert.Throws<InvalidOperationException>(() => new PricingResolver().Resolve(new ResolveRequest(
            ContractId,
            CustomerId,
            new Dictionary<string, string> { ["STO-CONT-DAY"] = "STORAGE" },
            D(2026, 10, 1),
            D(2026, 10, 31),
            candidates,
            DefaultPriority)));
    }

    [Fact]
    public void StateMatrixIsEnforced_ForAll64StatusPairs()
    {
        var all = PriceListTransitions.Allowed.Keys.ToArray();
        Assert.Equal(8, all.Length);

        foreach (var from in all)
        {
            var allowedTargets = PriceListTransitions.Allowed[from];
            foreach (var to in all)
            {
                if (allowedTargets.Contains(to))
                {
                    PriceListTransitions.Ensure(from, to);
                }
                else
                {
                    var ex = Assert.Throws<PortFlow.Shared.Domain.DomainException>(() => PriceListTransitions.Ensure(from, to));
                    Assert.Equal("PRC_INVALID_TRANSITION", ex.Code.Code);
                }
            }
        }

        // Approved addendum shortcut allows DRAFT -> APPROVED or EFFECTIVE directly.
        PriceListTransitions.Ensure("DRAFT", "APPROVED", approvedAddendum: true);
        PriceListTransitions.Ensure("DRAFT", "EFFECTIVE", approvedAddendum: true);
    }

    [Fact]
    public void ValidateNewVersionDates_EnforcesStartEndAndBilledThroughBoundaries()
    {
        var from = D(2026, 3, 1);
        var to = D(2026, 12, 31);
        var billed = D(2026, 10, 31);

        // Must be strictly after previous ValidFrom
        var exSameStart = Assert.Throws<PortFlow.Shared.Domain.DomainException>(() =>
            PortFlow.Pricing.Application.PricingApproval.ValidateNewVersionDates(from, to, null, from));
        Assert.Equal("PRC_NEW_VERSION_DATE_INVALID", exSameStart.Code.Code);

        // Must not be after previous ValidTo when bounded
        var exAfterEnd = Assert.Throws<PortFlow.Shared.Domain.DomainException>(() =>
            PortFlow.Pricing.Application.PricingApproval.ValidateNewVersionDates(from, to, null, D(2027, 1, 1)));
        Assert.Equal("PRC_NEW_VERSION_DATE_INVALID", exAfterEnd.Code.Code);

        // Must be strictly after BilledThrough when billed
        var exRetroactive = Assert.Throws<PortFlow.Shared.Domain.DomainException>(() =>
            PortFlow.Pricing.Application.PricingApproval.ValidateNewVersionDates(from, to, billed, D(2026, 10, 31)));
        Assert.Equal("PRC_RETROACTIVE_BILLED", exRetroactive.Code.Code);

        // Valid date after BilledThrough and within [ValidFrom+1 .. ValidTo] succeeds
        PortFlow.Pricing.Application.PricingApproval.ValidateNewVersionDates(from, to, billed, D(2026, 11, 1));
    }

    [Fact]
    public void LifecycleTransitions_AllowScheduledActivationSupersedeAndExpiry()
    {
        PortFlow.Pricing.Domain.PriceListTransitions.Ensure("APPROVED", "EFFECTIVE");
        PortFlow.Pricing.Domain.PriceListTransitions.Ensure("EFFECTIVE", "SUPERSEDED");
        PortFlow.Pricing.Domain.PriceListTransitions.Ensure("EFFECTIVE", "EXPIRED");

        // APPROVED cannot jump directly to EXPIRED or SUPERSEDED without passing through EFFECTIVE.
        Assert.Throws<PortFlow.Shared.Domain.DomainException>(() =>
            PortFlow.Pricing.Domain.PriceListTransitions.Ensure("APPROVED", "EXPIRED"));
        Assert.Throws<PortFlow.Shared.Domain.DomainException>(() =>
            PortFlow.Pricing.Domain.PriceListTransitions.Ensure("APPROVED", "SUPERSEDED"));
    }

    [Fact]
    public void BuildComparison_DetectsAddedRemovedChangedUnchangedAndHeaderDiffs()
    {
        var now = SystemClock.Instance.GetCurrentInstant();
        var left = new PortFlow.Pricing.Application.PriceListDetail(
            Guid.NewGuid(), "BG-2026-000001", "CUSTOMER", CustomerId, "STORAGE", "Giá cũ",
            1, 0, "VND", "SUPERSEDED", D(2026, 1, 1), D(2026, 10, 14),
            false, null, null, null, null, null, null, 1, now, null,
            [
                new("STO-CONT-DAY", "Lưu bãi", 100_000m, "CONT_DAY", 0, null),
                new("STO-REEFER", "Lưu lạnh", 200_000m, "CONT_DAY", 0, null),
                new("STO-OLD", "Dịch vụ cũ", 50_000m, "CONT_DAY", 0, null),
            ],
            null, []);

        var right = left with
        {
            Id = Guid.NewGuid(),
            Code = "BG-2026-000002",
            Name = "Giá mới",
            ListVersion = 2,
            Status = "EFFECTIVE",
            ValidFrom = D(2026, 10, 15),
            ValidTo = null,
            Lines =
            [
                new("STO-CONT-DAY", "Lưu bãi", 85_000m, "CONT_DAY", 0, null),
                new("STO-REEFER", "Lưu lạnh", 200_000m, "CONT_DAY", 0, null),
                new("STO-NEW", "Dịch vụ mới", 150_000m, "CONT_DAY", 0, null),
            ],
        };

        var cmp = PortFlow.Pricing.Application.PriceListService.BuildComparison(left, right);

        Assert.Equal("CHANGED", cmp.Lines.Single(l => l.ServiceCode == "STO-CONT-DAY").Change);
        Assert.Equal(-15.00m, cmp.Lines.Single(l => l.ServiceCode == "STO-CONT-DAY").DeltaPct);
        Assert.Equal("UNCHANGED", cmp.Lines.Single(l => l.ServiceCode == "STO-REEFER").Change);
        Assert.Equal("REMOVED", cmp.Lines.Single(l => l.ServiceCode == "STO-OLD").Change);
        Assert.Equal("ADDED", cmp.Lines.Single(l => l.ServiceCode == "STO-NEW").Change);
        Assert.Equal("Giá cũ", cmp.HeaderChanges["name"][0]);
        Assert.Equal("Giá mới", cmp.HeaderChanges["name"][1]);
        Assert.Equal("2026-10-14", cmp.HeaderChanges["validTo"][0]);
        Assert.Null(cmp.HeaderChanges["validTo"][1]);
    }

    [Theory]
    [InlineData(31, null)]
    [InlineData(30, 30)]
    [InlineData(28, 30)]
    [InlineData(16, 30)]
    [InlineData(15, 15)]
    [InlineData(8, 15)]
    [InlineData(7, 7)]
    [InlineData(1, 7)]
    [InlineData(0, null)]
    [InlineData(-1, null)]
    public void ResolveReminderThreshold_SelectsLowestCrossedThreshold(int daysLeft, int? expected)
    {
        Assert.Equal(expected, PortFlow.Pricing.Application.PricingApproval.ResolveReminderThreshold(daysLeft));
    }

    [Fact]
    public void BuildExpiringPage_HandlesCursorPaginationAndLastPage()
    {
        var id1 = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var id2 = Guid.Parse("00000000-0000-0000-0000-000000000002");
        var id3 = Guid.Parse("00000000-0000-0000-0000-000000000003");
        var owner = Guid.NewGuid();
        var dept = Guid.NewGuid();

        var rows = new List<PortFlow.Pricing.Api.ExpiringPriceListItem>
        {
            new(id1, "BG-1", "A", "GLOBAL", null, D(2026, 11, 20), owner, dept),
            new(id2, "BG-2", "B", "GLOBAL", null, D(2026, 11, 25), owner, dept),
            new(id3, "BG-3", "C", "GLOBAL", null, D(2026, 11, 30), owner, dept),
        };

        var page1 = PortFlow.Pricing.Application.PriceListService.BuildExpiringPage(rows, 2);
        Assert.True(page1.HasMore);
        Assert.Equal(2, page1.Items.Count);
        Assert.Equal(new PortFlow.Pricing.Api.ExpiringPriceListCursor(D(2026, 11, 25), id2), page1.NextCursor);

        var page2 = PortFlow.Pricing.Application.PriceListService.BuildExpiringPage([rows[2]], 2);
        Assert.False(page2.HasMore);
        Assert.Single(page2.Items);
        Assert.Null(page2.NextCursor);
    }
}
