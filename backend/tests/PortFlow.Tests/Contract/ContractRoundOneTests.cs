using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using NSubstitute;
using PortFlow.Contract.Api;
using PortFlow.Contract.Application;
using PortFlow.Contract.Domain;
using PortFlow.Contract.Web;
using PortFlow.Shared.Domain;

namespace PortFlow.Tests.Contract;

public sealed class ContractRoundOneTests
{
    private static readonly LocalDate Today = new(2026, 10, 24);
    private static readonly Instant Now = Instant.FromUtc(2026, 10, 24, 0, 0);

    [Theory]
    [InlineData(-1, false, false, false)]
    [InlineData(0, false, false, true)]
    [InlineData(2, false, false, true)]
    [InlineData(3, false, false, false)]
    [InlineData(0, true, false, false)]
    [InlineData(0, true, true, true)]
    [InlineData(2, true, true, true)]
    [InlineData(3, true, true, false)]
    public void ActivationRequiresBothDateBoundsAndSignature(int offset, bool requiresSign, bool signed, bool expected)
    {
        var c = ContractDomainTests.Create(ContractDomainTests.Draft(Today, Today.PlusDays(2)));
        c.Submit(Guid.NewGuid(), Now);
        c.MarkApproved(requiresSign, Now);
        if (signed) c.MarkSigned(Now);
        Assert.Equal(expected, c.CanActivate(Today.PlusDays(offset)));
        if (!expected)
            Assert.Throws<DomainException>(() => c.Activate(Today.PlusDays(offset), Now));
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    public void ExtensionDoesNotReactivateOutsideNewValidity(int newEndOffset, bool expected)
    {
        var c = ContractDomainTests.Create(ContractDomainTests.Draft(Today.PlusDays(-100), Today.PlusDays(-20)));
        c.Submit(Guid.NewGuid(), Now);
        c.MarkApproved(false, Now);
        c.Activate(Today.PlusDays(-100), Now);
        c.Expire(Today, Now);
        Assert.Equal(expected, c.ApplyExtension(Today.PlusDays(newEndOffset), Today, Now));
        Assert.Equal(expected ? ContractStatus.ACTIVE : ContractStatus.EXPIRED, c.Status);
        Assert.Equal(Today.PlusDays(newEndOffset), c.EffectiveTo);
    }

    [Theory]
    [InlineData("\"0\"", 0)]
    [InlineData(" \"12\" ", 12)]
    [InlineData("\"9223372036854775807\"", long.MaxValue)]
    public void IfMatchAcceptsQuotedVersions(string header, long expected) =>
        Assert.Equal(expected, ContractController.ParseVersion(header));

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("12")]
    [InlineData("abc12")]
    [InlineData("garbage")]
    [InlineData("\"\"")]
    [InlineData("\"-1\"")]
    [InlineData("\"+1\"")]
    [InlineData("\"1 2\"")]
    [InlineData("W/\"1\"")]
    [InlineData("*")]
    [InlineData("\"1\", \"2\"")]
    [InlineData("\"9223372036854775808\"")]
    public void IfMatchRejectsInvalidOrUnsupportedTags(string header) =>
        Assert.Equal(SysErrorCode.SYS_BAD_REQUEST, Assert.Throws<DomainException>(() => ContractController.ParseVersion(header)).Code);

    [Fact]
    public void IfMatchRemainsOptional() => Assert.Null(ContractController.ParseVersion(null));

    [Fact]
    public void CatalogRegistrationIsRequired()
    {
        using var services = new ServiceCollection().AddScoped<ServiceCodeChecker>().BuildServiceProvider();
        Assert.Throws<InvalidOperationException>(() => services.GetRequiredService<ServiceCodeChecker>());
    }

    [Fact]
    public async Task CatalogFailureIsNotAnEmptyValidationResult()
    {
        var catalog = Substitute.For<IContractServiceCatalog>();
        var error = new DomainException(SysErrorCode.SYS_INTERNAL, "Catalog unavailable");
        catalog.UnknownOrInactiveAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<IReadOnlySet<string>>(error));
        Assert.Same(error, await Assert.ThrowsAsync<DomainException>(() =>
            new ServiceCodeChecker(catalog).UnknownOrInactiveAsync(["UNKNOWN"])));
    }
}
