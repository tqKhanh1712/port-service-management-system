using System.Net;

using NSubstitute;

using PortFlow.Contract.Domain;
using PortFlow.Contract.Infrastructure;
using PortFlow.Customer.Api;
using PortFlow.Shared.Domain;

namespace PortFlow.Tests.Contract;

public sealed class ContractCustomerGuardTests
{
    [Theory]
    [InlineData("CUS_NOT_FOUND", HttpStatusCode.NotFound)]
    [InlineData("CUS_SUSPENDED", HttpStatusCode.Conflict)]
    public async Task Missing_or_suspended_customer_returns_contract_error(string code, HttpStatusCode status)
    {
        var customerId = Guid.NewGuid();
        var customers = Substitute.For<ICustomerQuery>();
        customers.EnsureCanSignNewContractAsync(customerId, Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new DomainException(new ErrorCode(code, status, "Customer guard failed"))));

        var error = await Assert.ThrowsAsync<DomainException>(() =>
            new ContractCustomerGuard(customers).EnsureCanCreateOrSubmitAsync(customerId));

        Assert.Same(ContractErrorCode.CTR_CUSTOMER_NOT_ACTIVE, error.Code);
        Assert.Equal(HttpStatusCode.Conflict, error.Code.Status);
    }

    [Fact]
    public async Task Active_customer_forwards_id_and_cancellation_to_transactional_customer_guard()
    {
        var customerId = Guid.NewGuid();
        using var cancellation = new CancellationTokenSource();
        var customers = Substitute.For<ICustomerQuery>();
        customers.EnsureCanSignNewContractAsync(customerId, cancellation.Token).Returns(Task.CompletedTask);

        await new ContractCustomerGuard(customers).EnsureCanCreateOrSubmitAsync(customerId, cancellation.Token);

        await customers.Received(1).EnsureCanSignNewContractAsync(customerId, cancellation.Token);
        Assert.Single(customers.ReceivedCalls());
    }

    [Theory]
    [InlineData("CUS_TAX_CODE_DUPLICATE")]
    [InlineData("SYS_FORBIDDEN")]
    public async Task Other_domain_errors_propagate_without_relabeling(string code)
    {
        var customerId = Guid.NewGuid();
        var original = new DomainException(new ErrorCode(code, HttpStatusCode.Conflict, "Original error"));
        var customers = Substitute.For<ICustomerQuery>();
        customers.EnsureCanSignNewContractAsync(customerId, Arg.Any<CancellationToken>())
            .Returns(Task.FromException(original));

        var error = await Assert.ThrowsAsync<DomainException>(() =>
            new ContractCustomerGuard(customers).EnsureCanCreateOrSubmitAsync(customerId));

        Assert.Same(original, error);
    }

    [Fact]
    public async Task Dependency_failure_is_not_reported_as_inactive_customer_or_success()
    {
        var customerId = Guid.NewGuid();
        var original = new InvalidOperationException("Customer storage unavailable");
        var customers = Substitute.For<ICustomerQuery>();
        customers.EnsureCanSignNewContractAsync(customerId, Arg.Any<CancellationToken>())
            .Returns(Task.FromException(original));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new ContractCustomerGuard(customers).EnsureCanCreateOrSubmitAsync(customerId));

        Assert.Same(original, error);
    }

    [Fact]
    public async Task Cancellation_propagates_without_becoming_a_customer_error()
    {
        var customerId = Guid.NewGuid();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var customers = Substitute.For<ICustomerQuery>();
        customers.EnsureCanSignNewContractAsync(customerId, cancellation.Token)
            .Returns(Task.FromCanceled(cancellation.Token));

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new ContractCustomerGuard(customers).EnsureCanCreateOrSubmitAsync(customerId, cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
    }
}
