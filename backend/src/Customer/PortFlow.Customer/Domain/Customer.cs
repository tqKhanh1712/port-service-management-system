using NodaTime;
using PortFlow.Shared.Domain;

namespace PortFlow.Customer.Domain;

public sealed class Customer : AggregateRoot<Guid>
{
    private Customer() { }
    public CustomerCode Code { get; private set; } = null!;
    public string Name { get; private set; } = "";
    public TaxCode TaxCode { get; private set; } = null!;
    public string? Address { get; private set; }
    public Representative Representative { get; private set; } = new(null, null);
    public IReadOnlyList<Contact> Contacts { get; private set; } = [];
    public CustomerStatus Status { get; private set; }
    public string? StatusReason { get; private set; }
    public Guid OwnerDepartmentId { get; private set; }
    public Instant CreatedAt { get; private set; }
    public Guid CreatedBy { get; private set; }
    public Instant UpdatedAt { get; private set; }
    public Guid UpdatedBy { get; private set; }

    public static Customer Create(Guid id, CustomerCode code, string? name, TaxCode taxCode, string? address,
        Representative? representative, IEnumerable<Contact>? contacts, Guid departmentId, Guid actorId, Instant now)
    {
        if (departmentId == Guid.Empty || actorId == Guid.Empty)
            throw new DomainException(SysErrorCode.SYS_VALIDATION, "A customer requires an owner department and actor");
        var customer = new Customer
        {
            Id = id, Code = code, TaxCode = taxCode, OwnerDepartmentId = departmentId,
            Status = CustomerStatus.ACTIVE, CreatedAt = now, CreatedBy = actorId,
        };
        customer.UpdateInfo(name, address, representative, contacts, actorId, now);
        return customer;
    }

    public void UpdateInfo(string? name, string? address, Representative? representative,
        IEnumerable<Contact>? contacts, Guid actorId, Instant now)
    {
        // Validate everything before changing the aggregate.
        var normalizedName = CustomerInformation.Name(name);
        var normalizedAddress = CustomerInformation.Text(address, 2000);
        var normalizedRepresentative = CustomerInformation.Representative(representative);
        var normalizedContacts = CustomerInformation.Contacts(contacts);
        Name = normalizedName;
        Address = normalizedAddress;
        Representative = normalizedRepresentative;
        Contacts = normalizedContacts;
        Touch(actorId, now);
    }

    public void Suspend(string? reason, Guid actorId, Instant now)
    {
        if (Status != CustomerStatus.ACTIVE) throw new DomainException(CustomerError.CUS_INVALID_STATE);
        var validReason = Reason(reason, 10);
        Status = CustomerStatus.SUSPENDED;
        StatusReason = validReason;
        Touch(actorId, now);
    }

    public void Reactivate(string? reason, Guid actorId, Instant now)
    {
        if (Status != CustomerStatus.SUSPENDED) throw new DomainException(CustomerError.CUS_INVALID_STATE);
        var validReason = Reason(reason, 1);
        Status = CustomerStatus.ACTIVE;
        StatusReason = validReason;
        Touch(actorId, now);
    }

    public void EnsureCanSignNewContract()
    {
        if (Status != CustomerStatus.ACTIVE) throw new DomainException(CustomerError.CUS_SUSPENDED);
    }

    private static string Reason(string? reason, int minimum)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length < minimum || reason.Trim().Length > 2000)
            throw new DomainException(CustomerError.CUS_REASON_REQUIRED, $"Reason must contain {minimum}–2000 characters");
        return reason.Trim();
    }

    private void Touch(Guid actorId, Instant now) { UpdatedBy = actorId; UpdatedAt = now; }
}
