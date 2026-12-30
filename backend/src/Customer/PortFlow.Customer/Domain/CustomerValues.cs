using System.Net.Mail;
using System.Text.RegularExpressions;
using PortFlow.Shared.Domain;

namespace PortFlow.Customer.Domain;

public sealed record TaxCode
{
    private TaxCode(string value) => Value = value;
    public string Value { get; }

    public static TaxCode Of(string? raw)
    {
        var value = string.Concat((raw ?? "").Where(c => !char.IsWhiteSpace(c) && c != '.'));
        if (!Regex.IsMatch(value, @"^[0-9]{10}(-[0-9]{3})?$", RegexOptions.CultureInvariant))
            throw new DomainException(CustomerError.CUS_TAX_CODE_INVALID);
        return new TaxCode(value);
    }

    // Never print the full tax code in diagnostic messages.
    public override string ToString() => Value[..4] + "****" + Value[^2..];
}

public sealed record CustomerCode
{
    private CustomerCode(string value) => Value = value;
    public string Value { get; }
    public static CustomerCode Of(string value)
    {
        if (!Regex.IsMatch(value, "^KH[0-9]{6}$", RegexOptions.CultureInvariant))
            throw new DomainException(SysErrorCode.SYS_VALIDATION, "Customer code must have six digits");
        return new CustomerCode(value);
    }
    public static CustomerCode FromSequence(long value)
    {
        if (value is < 1 or > 999999)
            throw new DomainException(SysErrorCode.SYS_VALIDATION, "Customer code sequence exhausted");
        return Of("KH" + value.ToString("D6", System.Globalization.CultureInfo.InvariantCulture));
    }
}

public sealed record Representative(string? FullName, string? Position);
public sealed record Contact(string? Name, string? Email, string? Phone, string? Role, bool Primary);
public enum CustomerStatus { ACTIVE, SUSPENDED }

public static class CustomerInformation
{
    public static string Name(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 500)
            throw new DomainException(SysErrorCode.SYS_VALIDATION, "Customer name is required (maximum 500 characters)");
        return name.Trim();
    }

    public static string? Text(string? value, int maximum)
    {
        var text = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        if (text?.Length > maximum)
            throw new DomainException(SysErrorCode.SYS_VALIDATION, $"Text exceeds {maximum} characters");
        return text;
    }

    public static Representative Representative(Representative? value) =>
        new(Text(value?.FullName, 200), Text(value?.Position, 200));

    public static IReadOnlyList<Contact> Contacts(IEnumerable<Contact>? values)
    {
        var contacts = (values ?? []).Take(101).Select(c =>
        {
            if (c is null) throw new DomainException(SysErrorCode.SYS_VALIDATION, "Contact cannot be null");
            var email = Text(c.Email, 254);
            var phone = Text(c.Phone, 32);
            if (email is not null && (!MailAddress.TryCreate(email, out var parsed) || parsed.Address != email))
                throw new DomainException(SysErrorCode.SYS_VALIDATION, "Invalid contact email");
            if (phone is not null && (!Regex.IsMatch(phone, @"^\+?[0-9][0-9 ()\-]{5,29}[0-9]$")
                || phone.Count(c => c is >= '0' and <= '9') is < 7 or > 15))
                throw new DomainException(SysErrorCode.SYS_VALIDATION, "Invalid contact phone");
            return new Contact(Text(c.Name, 200), email, phone, Text(c.Role, 200), c.Primary);
        }).ToArray();
        if (contacts.Length > 100)
            throw new DomainException(SysErrorCode.SYS_VALIDATION, "At most 100 contacts are allowed");
        if (contacts.Length > 0 && !contacts.Any(c => c.Primary))
            throw new DomainException(SysErrorCode.SYS_VALIDATION, "At least one contact must be primary");
        return Array.AsReadOnly(contacts);
    }
}
