using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NodaTime;
using NSubstitute;
using PortFlow.Billing.Api;
using PortFlow.Contract.Api;
using PortFlow.Customer.Api;
using PortFlow.Customer.Application;
using PortFlow.Customer.Domain;
using PortFlow.Identity.Api;
using PortFlow.Pricing.Api;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Security;
using PortFlow.Shared.Time;

namespace PortFlow.Tests.Customer;

public sealed class CustomerOverviewTests
{
    private static readonly Instant Now = Instant.FromUtc(2026, 10, 18, 0, 0);
    private readonly ICustomerAccess _access = Substitute.For<ICustomerAccess>();
    private readonly ICurrentUser _actor = Substitute.For<ICurrentUser>();
    private readonly IContractQuery _contracts = Substitute.For<IContractQuery>();
    private readonly IPriceListQuery _prices = Substitute.For<IPriceListQuery>();
    private readonly IPaymentSheetQuery _payments = Substitute.For<IPaymentSheetQuery>();
    private readonly CustomerSnapshot _customer = new(Guid.NewGuid(), "KH000001", "Example", "0101234567", null,
        new(null, null), [], "ACTIVE", null, Guid.NewGuid(), 0, Now, Guid.NewGuid(), Now, Guid.NewGuid());

    public CustomerOverviewTests()
    {
        _actor.Permissions.Returns(new HashSet<string> { Permission.CONTRACT_READ, Permission.PRICE_LIST_READ, Permission.PAYMENT_SHEET_READ });
        _access.GetAsync(_actor, _customer.Id, Arg.Any<CancellationToken>()).Returns(_customer);
        _contracts.OverviewByCustomerAsync(_customer.Id, _actor, Arg.Any<CancellationToken>()).Returns(
            new CustomerContracts(2, new Dictionary<string, long> { ["ACTIVE"] = 1, ["DRAFT"] = 1 }, [],
                [new(Guid.NewGuid(), "HD-EXPIRING", "Test", "ACTIVE", new(2026, 1, 1), new(2026, 11, 12))]));
        _prices.OverviewByCustomerAsync(_customer.Id, _actor, Arg.Any<CancellationToken>()).Returns(new CustomerPriceLists(
            [new(Guid.NewGuid(), "BG-1", "SERVICE", "Price", 1, "EFFECTIVE", new(2026, 1, 1), null, "VND")]));
        _payments.OverviewByCustomerAsync(_customer.Id, _actor, Arg.Any<CancellationToken>()).Returns(
            new CustomerPaymentSheets(3, Money.Of(1000m, "VND"), [new(Guid.NewGuid(), "BTT-1", "ISSUED", 1000m, "VND")]));
    }

    [Fact]
    public async Task Composes_all_three_modules_and_builds_expiration_warning()
    {
        await using var provider = Provider();
        var response = await Query(provider).GetAsync(_customer.Id, _actor, default);
        Assert.Equal(2, response.Contracts!.Total);
        Assert.Single(response.PriceLists!.Effective);
        Assert.Equal(3, response.PaymentSheets!.Total);
        Assert.Equal(1000m, response.PaymentSheets.OutstandingTotal!.Amount);
        Assert.Contains("Hợp đồng HD-EXPIRING hết hạn trong 25 ngày", response.Warnings);
        var alert = Assert.Single(response.Alerts!);
        Assert.Equal("CONTRACT_EXPIRING", alert.Code);
        Assert.Equal("CONTRACT", alert.DocumentType);
        Assert.Equal(response.Contracts.ExpiringSoon[0].Id, alert.DocumentId);
        Assert.Equal("HD-EXPIRING", alert.Reference);
        Assert.Equal(new LocalDate(2026, 11, 12), alert.DueDate);
        Assert.Equal(25, alert.DaysLeft);
    }

    [Theory]
    [InlineData(16, 59, 1)]
    [InlineData(17, 0, 0)]
    public async Task Expiration_uses_business_date_across_local_midnight(int hour, int minute, int expectedDays)
    {
        var id = Guid.NewGuid();
        _contracts.OverviewByCustomerAsync(_customer.Id, _actor, Arg.Any<CancellationToken>()).Returns(
            new CustomerContracts(1, new Dictionary<string, long> { ["ACTIVE"] = 1 }, [],
                [new(id, "HD-MIDNIGHT", "Test", "ACTIVE", new(2026, 1, 1), new(2026, 10, 19))]));
        await using var provider = Provider();
        var query = new CustomerOverviewQuery(_access, provider.GetRequiredService<IServiceScopeFactory>(),
            new FixedClock(Instant.FromUtc(2026, 10, 18, hour, minute)), Options.Create(new CustomerOverviewOptions()),
            NullLogger<CustomerOverviewQuery>.Instance);

        var response = await query.GetAsync(_customer.Id, _actor, default);

        var alert = Assert.Single(response.Alerts!);
        Assert.Equal(id, alert.DocumentId);
        Assert.Equal(expectedDays, alert.DaysLeft);
        Assert.Contains($"Hợp đồng HD-MIDNIGHT hết hạn trong {expectedDays} ngày", response.Warnings);
    }

    [Fact]
    public async Task Forbidden_contract_branch_does_not_disclose_alerts()
    {
        _actor.Permissions.Returns(new HashSet<string>());
        await using var provider = Provider();
        var response = await Query(provider).GetAsync(_customer.Id, _actor, default);
        Assert.Empty(response.Alerts!);
        Assert.Contains("contracts: FORBIDDEN", response.Warnings);
        await _contracts.DidNotReceive().OverviewByCustomerAsync(Arg.Any<Guid>(), Arg.Any<ICurrentUser>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_failed_branch_does_not_erase_other_data_or_leak_exception_details()
    {
        _payments.OverviewByCustomerAsync(_customer.Id, _actor, Arg.Any<CancellationToken>())
            .Returns(Task.FromException<CustomerPaymentSheets>(new InvalidOperationException("secret SQL error")));
        await using var provider = Provider();
        var response = await Query(provider).GetAsync(_customer.Id, _actor, default);
        Assert.NotNull(response.Contracts);
        Assert.NotNull(response.PriceLists);
        Assert.Null(response.PaymentSheets);
        Assert.Contains("paymentSheets: UNAVAILABLE", response.Warnings);
        Assert.DoesNotContain(response.Warnings, w => w.Contains("secret"));
    }

    [Fact]
    public async Task Timeout_is_bounded_even_if_provider_ignores_cancellation()
    {
        var pending = new TaskCompletionSource<CustomerPaymentSheets>(TaskCreationOptions.RunContinuationsAsynchronously);
        _payments.OverviewByCustomerAsync(_customer.Id, _actor, Arg.Any<CancellationToken>()).Returns(pending.Task);
        await using var provider = Provider();
        try
        {
            var response = await Query(provider, TimeSpan.FromMilliseconds(50)).GetAsync(_customer.Id, _actor, default)
                .WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Null(response.PaymentSheets);
            Assert.Contains("paymentSheets: TIMEOUT", response.Warnings);
            Assert.NotNull(response.Contracts);
        }
        finally { pending.TrySetResult(new(0, Money.Zero("VND"), [])); }
    }

    [Fact]
    public async Task Forbidden_branch_is_not_invoked()
    {
        _actor.Permissions.Returns(new HashSet<string> { Permission.CONTRACT_READ });
        await using var provider = Provider();
        var response = await Query(provider).GetAsync(_customer.Id, _actor, default);
        Assert.Null(response.PriceLists);
        Assert.Null(response.PaymentSheets);
        Assert.Contains("priceLists: FORBIDDEN", response.Warnings);
        await _payments.DidNotReceive().OverviewByCustomerAsync(Arg.Any<Guid>(), Arg.Any<ICurrentUser>(), Arg.Any<CancellationToken>());
        await _prices.DidNotReceive().OverviewByCustomerAsync(Arg.Any<Guid>(), Arg.Any<ICurrentUser>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Invisible_customer_is_rejected_before_related_queries()
    {
        _access.GetAsync(_actor, _customer.Id, Arg.Any<CancellationToken>())
            .Returns(Task.FromException<CustomerSnapshot>(new DomainException(CustomerError.CUS_NOT_FOUND)));
        await using var provider = Provider();
        var ex = await Assert.ThrowsAsync<DomainException>(() => Query(provider).GetAsync(_customer.Id, _actor, default));
        Assert.Equal(CustomerError.CUS_NOT_FOUND, ex.Code);
        await _contracts.DidNotReceive().OverviewByCustomerAsync(Arg.Any<Guid>(), Arg.Any<ICurrentUser>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Request_cancellation_is_not_converted_to_partial_success()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await using var provider = Provider();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Query(provider).GetAsync(_customer.Id, _actor, cancellation.Token));
    }

    [Fact]
    public async Task Each_branch_uses_a_distinct_scope_and_passes_the_original_actor()
    {
        var scopeIds = new List<Guid>();
        var services = new ServiceCollection();
        services.AddScoped(_ => new ScopeMarker());
        services.AddScoped<IContractQuery>(sp => { scopeIds.Add(sp.GetRequiredService<ScopeMarker>().Id); return _contracts; });
        services.AddScoped<IPriceListQuery>(sp => { scopeIds.Add(sp.GetRequiredService<ScopeMarker>().Id); return _prices; });
        services.AddScoped<IPaymentSheetQuery>(sp => { scopeIds.Add(sp.GetRequiredService<ScopeMarker>().Id); return _payments; });
        await using var provider = services.BuildServiceProvider();
        await Query(provider).GetAsync(_customer.Id, _actor, default);
        Assert.Equal(3, scopeIds.Distinct().Count());
        await _payments.Received(1).OverviewByCustomerAsync(_customer.Id, _actor, Arg.Any<CancellationToken>());
    }

    private ServiceProvider Provider() => new ServiceCollection().AddScoped(_ => _contracts)
        .AddScoped(_ => _prices).AddScoped(_ => _payments).BuildServiceProvider();

    private CustomerOverviewQuery Query(ServiceProvider provider, TimeSpan? timeout = null) =>
        new(_access, provider.GetRequiredService<IServiceScopeFactory>(), new FixedClock(),
            Options.Create(new CustomerOverviewOptions { BranchTimeout = timeout ?? TimeSpan.FromSeconds(2) }),
            NullLogger<CustomerOverviewQuery>.Instance);

    private sealed class FixedClock(Instant? now = null) : IBusinessClock
    {
        public Instant Now() => now ?? CustomerOverviewTests.Now;
        public DateTimeZone Zone => IBusinessClock.DefaultZone;
    }
    private sealed class ScopeMarker { public Guid Id { get; } = Guid.NewGuid(); }
}
