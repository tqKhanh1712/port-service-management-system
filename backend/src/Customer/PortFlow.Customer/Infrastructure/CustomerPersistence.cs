using Dapper;
using Microsoft.EntityFrameworkCore;
using PortFlow.Customer.Domain;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Persistence;

namespace PortFlow.Customer.Infrastructure;

public sealed class CustomerCodeGenerator(DbSession session)
{
    public async Task<CustomerCode> NextAsync(CancellationToken ct)
    {
        var connection = await session.OpenAsync(ct);
        // Reserve KH900001..KH900003 already used by the demo seed, even in databases without the seed.
        while (true)
        {
            var next = await connection.ExecuteScalarAsync<long>(new CommandDefinition(
                "SELECT nextval('customer.customer_code_seq')", transaction: session.Transaction, cancellationToken: ct));
            if (next is >= 900001 and <= 900003) continue;
            return CustomerCode.FromSequence(next);
        }
    }
}

public sealed class CustomerConstraintMapping : IConstraintErrorMapping
{
    public IReadOnlyDictionary<string, IErrorCode> Mappings { get; } = new Dictionary<string, IErrorCode>
    {
        ["uq_customer_taxcode"] = CustomerError.CUS_TAX_CODE_DUPLICATE,
        ["ck_customer_taxcode"] = CustomerError.CUS_TAX_CODE_INVALID,
        ["ck_suspend_reason"] = CustomerError.CUS_REASON_REQUIRED,
        ["ck_customer_reason_length"] = CustomerError.CUS_REASON_REQUIRED,
    };

    public static async Task SaveAsync(CustomerDbContext db, CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new DomainException(CustomerError.CUS_VERSION_CONFLICT); }
    }
}
