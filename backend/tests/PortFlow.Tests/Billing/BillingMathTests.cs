using NSubstitute;
using PortFlow.Billing;
using PortFlow.Shared.Domain;

namespace PortFlow.Tests.Billing;

public class BillingMathTests
{
    [Fact]
    public void CalculatesPriceAndTaxPerLineWithDecimalRounding()
    {
        var (auto, amount, tax) = BillingMath.Calculate(3.333m, 1250000m, -100000m, 0.08m);
        Assert.Equal(4166250m, auto);
        Assert.Equal(4066250m, amount);
        Assert.Equal(325300m, tax);
    }

    [Fact]
    public void RejectsManualReductionThatMakesLineNegative()
    {
        var error = Assert.Throws<DomainException>(() => BillingMath.Calculate(1m, 100000m, -100001m, 0m));
        Assert.Equal(BillingError.NegativeTotal, error.Code);
    }

    [Fact]
    public void SumsCalculatedLinesWithoutDoubleRounding()
    {
        var lines = new[]
        {
            new LineRow { Amount = 1000000m, TaxAmount = 80000m },
            new LineRow { Amount = 200000m, TaxAmount = 16000m }
        };
        Assert.Equal((1200000m, 96000m, 1296000m), BillingMath.Totals(lines));
    }

    [Fact]
    public async Task CustomerQueryRejectsActorWithoutPaymentSheetReadPermission()
    {
        var actor = NSubstitute.Substitute.For<PortFlow.Shared.Security.ICurrentUser>();
        actor.Permissions.Returns(new HashSet<string>());
        var query = new BillingCustomerQuery(null!);

        var overviewError = await Assert.ThrowsAsync<DomainException>(
            () => query.OverviewByCustomerAsync(Guid.NewGuid(), actor));
        var listError = await Assert.ThrowsAsync<DomainException>(
            () => query.ListByCustomerAsync(Guid.NewGuid(), actor, 0, 20));

        Assert.Equal(SysErrorCode.SYS_FORBIDDEN, overviewError.Code);
        Assert.Equal(SysErrorCode.SYS_FORBIDDEN, listError.Code);
    }

    [Theory]
    [InlineData(-1, 20)]
    [InlineData(0, 0)]
    [InlineData(0, 101)]
    public async Task CustomerQueryRejectsInvalidPagination(int page, int size)
    {
        var actor = NSubstitute.Substitute.For<PortFlow.Shared.Security.ICurrentUser>();
        actor.Permissions.Returns(new HashSet<string> { PortFlow.Identity.Api.Permission.PAYMENT_SHEET_READ });
        var query = new BillingCustomerQuery(null!);

        var error = await Assert.ThrowsAsync<DomainException>(
            () => query.ListByCustomerAsync(Guid.NewGuid(), actor, page, size));

        Assert.Equal(SysErrorCode.SYS_VALIDATION, error.Code);
    }
}
