using Microsoft.EntityFrameworkCore;
using PortFlow.Customer.Api;
using PortFlow.Customer.Api.Events;
using PortFlow.Customer.Domain;
using PortFlow.Customer.Infrastructure;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Events;
using PortFlow.Shared.Id;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Security;
using PortFlow.Shared.Time;
using CustomerEntity = PortFlow.Customer.Domain.Customer;

namespace PortFlow.Customer.Application;

public sealed record CreateCustomerCommand(string? Name, string? TaxCode, string? Address,
    Representative? Representative, IReadOnlyList<Contact>? Contacts);
public sealed record UpdateCustomerCommand(string? Name, string? Address, Representative? Representative,
    IReadOnlyList<Contact>? Contacts);

public sealed class CustomerService(CustomerDbContext db, CustomerReadRepository read, CustomerCodeGenerator codes,
    ICustomerAccess access, ITransactionRunner transactions, CustomerHistory history, DomainEventPublisher events,
    EventMetadataFactory metadata, IBusinessClock clock)
{
    public Task<CustomerSnapshot> CreateAsync(ICurrentUser actor, CreateCustomerCommand command, CancellationToken ct) =>
        transactions.ExecuteAsync(async token =>
        {
            var taxCode = TaxCode.Of(command.TaxCode);
            if (await read.TaxCodeExistsAsync(taxCode.Value, token)) throw new DomainException(CustomerError.CUS_TAX_CODE_DUPLICATE);
            var customer = CustomerEntity.Create(UuidV7.Next(), await codes.NextAsync(token), command.Name, taxCode,
                command.Address, command.Representative, command.Contacts, actor.DepartmentId ?? Guid.Empty, actor.Id, clock.Now());
            db.Customers.Add(customer);
            await CustomerConstraintMapping.SaveAsync(db, token);
            var after = Snapshot(customer);
            var meta = metadata.Create(actor);
            await history.AppendAsync(meta, "CREATED", null, after, null, ["name", "taxCode", "address", "representative", "contacts", "status"], token);
            await events.PublishAsync(new CustomerCreated(meta, after.Id, after.Code, after.Name, after), token);
            return after;
        }, ct);

    public Task<CustomerSnapshot> UpdateAsync(ICurrentUser actor, Guid id, long version, UpdateCustomerCommand command, CancellationToken ct) =>
        transactions.ExecuteAsync(async token =>
        {
            var customer = await ForWriteAsync(actor, id, token);
            if (customer.Version != version) throw new DomainException(CustomerError.CUS_VERSION_CONFLICT);
            var before = Snapshot(customer);
            customer.UpdateInfo(command.Name, command.Address, command.Representative, command.Contacts, actor.Id, clock.Now());
            // A successful PUT consumes the supplied version, including a no-op PUT.
            db.Entry(customer).Property(c => c.UpdatedAt).IsModified = true;
            await CustomerConstraintMapping.SaveAsync(db, token);
            var after = Snapshot(customer);
            var changed = Changes(before, after);
            var meta = metadata.Create(actor);
            await history.AppendAsync(meta, "UPDATED", before, after, null, changed, token);
            await events.PublishAsync(new CustomerUpdated(meta, id, changed, before, after), token);
            return after;
        }, ct);

    public Task<CustomerSnapshot> ChangeStatusAsync(ICurrentUser actor, Guid id, bool suspend, string? reason, CancellationToken ct) =>
        transactions.ExecuteAsync(async token =>
        {
            var customer = await ForWriteAsync(actor, id, token);
            var before = Snapshot(customer);
            if (suspend) customer.Suspend(reason, actor.Id, clock.Now());
            else customer.Reactivate(reason, actor.Id, clock.Now());
            await CustomerConstraintMapping.SaveAsync(db, token);
            var after = Snapshot(customer);
            var meta = metadata.Create(actor);
            await history.AppendAsync(meta, suspend ? "SUSPENDED" : "REACTIVATED", before, after,
                after.StatusReason, ["status", "statusReason"], token);
            IDomainEvent @event = suspend
                ? new CustomerSuspended(meta, id, after.Code, after.StatusReason!, before, after)
                : new CustomerReactivated(meta, id, after.StatusReason!, before, after);
            await events.PublishAsync(@event, token);
            return after;
        }, ct);

    private async Task<CustomerEntity> ForWriteAsync(ICurrentUser actor, Guid id, CancellationToken ct)
    {
        var department = await access.DepartmentAsync(actor, ct, write: true);
        return await db.Customers.SingleOrDefaultAsync(c => c.Id == id && (department == null || c.OwnerDepartmentId == department), ct)
            ?? throw new DomainException(CustomerError.CUS_NOT_FOUND);
    }

    public static CustomerSnapshot Snapshot(CustomerEntity c) => new(c.Id, c.Code.Value, c.Name, c.TaxCode.Value, c.Address,
        new(c.Representative.FullName, c.Representative.Position),
        c.Contacts.Select(v => new CustomerContact(v.Name, v.Email, v.Phone, v.Role, v.Primary)).ToArray(),
        c.Status.ToString(), c.StatusReason, c.OwnerDepartmentId, c.Version ?? 0, c.CreatedAt, c.CreatedBy, c.UpdatedAt, c.UpdatedBy);

    private static IReadOnlyList<string> Changes(CustomerSnapshot a, CustomerSnapshot b)
    {
        var fields = new List<string>();
        if (a.Name != b.Name) fields.Add("name");
        if (a.Address != b.Address) fields.Add("address");
        if (a.Representative != b.Representative) fields.Add("representative");
        if (!a.Contacts.SequenceEqual(b.Contacts)) fields.Add("contacts");
        return fields;
    }
}
