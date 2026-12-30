using NodaTime;
using PortFlow.Customer.Application;
using PortFlow.Customer.Domain;
using PortFlow.Customer.Infrastructure;
using PortFlow.Customer.Web;
using PortFlow.Shared.Domain;
using CustomerEntity = PortFlow.Customer.Domain.Customer;

namespace PortFlow.Tests.Customer;

public class CustomerDomainTests
{
    private static readonly Instant Now = Instant.FromUtc(2026, 10, 18, 0, 0);
    private static readonly Guid Actor = Guid.NewGuid();

    [Theory]
    [InlineData("0101 234 567", "0101234567")]
    [InlineData("0101.234.567", "0101234567")]
    [InlineData("\t0101234567-001\r\n", "0101234567-001")]
    [InlineData("0101\u00a0234 567", "0101234567")]
    public void Tax_code_normalizes_before_comparison(string raw, string expected) =>
        Assert.Equal(TaxCode.Of(expected), TaxCode.Of(raw));

    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData("123")] [InlineData("0101234567001")]
    [InlineData("abcdefghij")] [InlineData("０１０１２３４５６７")] [InlineData("0101234567-01")]
    public void Invalid_tax_code_has_customer_error(string? raw) =>
        Error(CustomerError.CUS_TAX_CODE_INVALID, () => TaxCode.Of(raw));

    [Fact]
    public void Tax_code_diagnostics_are_masked() => Assert.Equal("0101****67", TaxCode.Of("0101234567").ToString());

    [Fact]
    public void Creation_is_active_and_information_is_normalized()
    {
        var customer = Create();
        Assert.Equal(CustomerStatus.ACTIVE, customer.Status);
        Assert.Equal("Example", customer.Name);
        Assert.Equal("KH000001", customer.Code.Value);
        Assert.Equal(Actor, customer.CreatedBy);
        Assert.Equal(Now, customer.CreatedAt);
        customer.EnsureCanSignNewContract();
    }

    [Fact]
    public void Suspend_blocks_new_contracts_but_allows_information_updates_and_reactivation()
    {
        var customer = Create();
        customer.Suspend("  Pending reconciliation  ", Actor, Now);
        Assert.Equal("Pending reconciliation", customer.StatusReason);
        Error(CustomerError.CUS_SUSPENDED, customer.EnsureCanSignNewContract);
        customer.UpdateInfo("Updated", "New address", null, [], Actor, Now);
        Assert.Equal(CustomerStatus.SUSPENDED, customer.Status);
        customer.Reactivate("Resolved", Actor, Now);
        Assert.Equal(CustomerStatus.ACTIVE, customer.Status);
        Assert.Equal("Resolved", customer.StatusReason);
    }

    [Fact]
    public void Invalid_transitions_are_rejected()
    {
        var customer = Create();
        Error(CustomerError.CUS_INVALID_STATE, () => customer.Reactivate("Resolved", Actor, Now));
        customer.Suspend("Pending reconciliation", Actor, Now);
        Error(CustomerError.CUS_INVALID_STATE, () => customer.Suspend("Another reason", Actor, Now));
    }

    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData("         ")] [InlineData("123456789")]
    public void Suspend_requires_ten_trimmed_characters(string? reason)
    {
        var customer = Create();
        Error(CustomerError.CUS_REASON_REQUIRED, () => customer.Suspend(reason, Actor, Now));
        Assert.Equal(CustomerStatus.ACTIVE, customer.Status);
    }

    [Fact]
    public void Reactivate_requires_a_reason()
    {
        var customer = Create();
        customer.Suspend("Pending reconciliation", Actor, Now);
        Error(CustomerError.CUS_REASON_REQUIRED, () => customer.Reactivate(" ", Actor, Now));
        Assert.Equal(CustomerStatus.SUSPENDED, customer.Status);
    }

    [Fact]
    public void Contacts_require_at_least_one_primary_but_allow_multiple()
    {
        var customer = Create();
        Error(SysErrorCode.SYS_VALIDATION, () => customer.UpdateInfo("New", null, null,
            [new("A", "a@example.com", "0903000111", null, false)], Actor, Now));
        Assert.Equal("Example", customer.Name); // failed validation must not mutate the aggregate
        customer.UpdateInfo("New", null, null,
            [new("A", null, null, null, true), new("B", null, null, null, true)], Actor, Now);
        Assert.Equal(2, customer.Contacts.Count);
    }

    [Theory]
    [InlineData("bad email", "0903000111")]
    [InlineData("Display <a@example.com>", "0903000111")]
    [InlineData("a@example.com", "abc")]
    [InlineData("a@example.com", "1     2")]
    [InlineData("a@example.com", "09030001111111111111")]
    public void Invalid_contact_information_is_rejected(string email, string phone) =>
        Error(SysErrorCode.SYS_VALIDATION, () => Create().UpdateInfo("Name", null, null,
            [new("A", email, phone, null, true)], Actor, Now));

    [Fact]
    public void Contacts_are_defensively_copied()
    {
        Contact[] contacts = [new("A", "a@example.com", "+84 903 000 111", "Owner", true)];
        var customer = Create();
        customer.UpdateInfo("New", null, null, contacts, Actor, Now);
        contacts[0] = new("Changed externally", null, null, null, false);
        Assert.Equal("A", customer.Contacts[0].Name);
    }

    [Theory]
    [InlineData("0", 0)] [InlineData("\"42\"", 42)] [InlineData(" 17 ", 17)]
    public void If_match_accepts_numeric_and_quoted_versions(string value, long expected) =>
        Assert.Equal(expected, CustomerController.ParseVersion(value));

    [Theory]
    [InlineData("")] [InlineData("*")] [InlineData("-1")] [InlineData("W/\"0\"")]
    [InlineData("1,2")] [InlineData("\"1")] [InlineData("+1")]
    public void If_match_rejects_missing_or_ambiguous_versions(string value) =>
        Error(SysErrorCode.SYS_VALIDATION, () => CustomerController.ParseVersion(value));

    [Theory]
    [InlineData("name; DROP TABLE customer.customer")]
    [InlineData("name,desc;drop")]
    [InlineData("createdAt,desc,code")]
    public void Sort_is_allowlisted(string sort) =>
        Error(SysErrorCode.SYS_VALIDATION, () => new CustomerSearch(Sort: sort).Validate());

    [Fact]
    public void Pagination_and_status_are_bounded()
    {
        Error(SysErrorCode.SYS_VALIDATION, () => new CustomerSearch(Size: 101).Validate());
        Error(SysErrorCode.SYS_VALIDATION, () => new CustomerSearch(Page: -1).Validate());
        Error(SysErrorCode.SYS_VALIDATION, () => new CustomerSearch(Page: int.MaxValue).Validate());
        Error(SysErrorCode.SYS_VALIDATION, () => new CustomerSearch(Status: "DELETED").Validate());
        new CustomerSearch(Status: "ACTIVE", Size: 100, Sort: "name,asc").Validate();
    }

    [Theory]
    [InlineData(0)] [InlineData(1000000)]
    public void Code_cannot_exceed_six_digit_range(long next) =>
        Error(SysErrorCode.SYS_VALIDATION, () => CustomerCode.FromSequence(next));

    private static CustomerEntity Create() => CustomerEntity.Create(Guid.NewGuid(), CustomerCode.FromSequence(1), " Example ",
        TaxCode.Of("0101234567"), null, null, [], Guid.NewGuid(), Actor, Now);
    private static void Error(IErrorCode code, Action action) => Assert.Equal(code, Assert.Throws<DomainException>(action).Code);
}
