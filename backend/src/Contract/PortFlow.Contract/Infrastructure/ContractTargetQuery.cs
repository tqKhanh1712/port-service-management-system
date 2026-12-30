using Dapper;
using NodaTime;
using PortFlow.Contract.Api;
using PortFlow.Shared.Persistence;

namespace PortFlow.Contract.Infrastructure;

// Compatibility lookups used by existing consumers; preserves their current SQL semantics.
public sealed class ContractTargetQuery(DbSession session)
{
    private const string Select = @"
        SELECT id, number, title, customer_id AS CustomerId, status,
               effective_from AS EffectiveFrom, effective_to AS EffectiveTo,
               owner_department_id AS OwnerDepartmentId
        FROM contract.contract";

    public async Task<IReadOnlyList<ContractTarget>> SearchAsync(string? q, Guid? department, CancellationToken ct = default)
    {
        var conn = await session.OpenAsync(ct);
        var rows = await conn.QueryAsync<ContractTarget>(new CommandDefinition($@"
            {Select}
            WHERE (@department::uuid IS NULL OR owner_department_id = @department)
              AND (number ILIKE @search OR title ILIKE @search)
            ORDER BY number DESC
            LIMIT 20",
            new { department, search = $"%{q}%" },
            session.Transaction,
            cancellationToken: ct));
        return rows.ToList();
    }

    public async Task<ContractTarget?> FindAsync(Guid id, CancellationToken ct = default)
    {
        var conn = await session.OpenAsync(ct);
        var result = await conn.QuerySingleOrDefaultAsync<ContractTarget>(new CommandDefinition(
            $"{Select} WHERE id = @id",
            new { id },
            session.Transaction,
            cancellationToken: ct));

        if (result is not null)
        {
            result.Services = (await conn.QueryAsync<ContractService>(new CommandDefinition(
                "SELECT service_code AS ServiceCode, mandatory FROM contract.contract_service WHERE contract_id = @id ORDER BY service_code",
                new { id },
                session.Transaction,
                cancellationToken: ct))).ToList();
        }
        return result;
    }

    public async Task<ContractTarget?> TermsAtAsync(Guid id, LocalDate at, CancellationToken ct = default)
    {
        var contract = await FindAsync(id, ct);
        if (contract is null)
            return null;

        var conn = await session.OpenAsync(ct);
        var ends = await conn.QueryAsync<LocalDate>(new CommandDefinition(@"
            SELECT effective_to
            FROM contract.contract_terms
            WHERE contract_id = @id AND valid_from <= @at
            ORDER BY valid_from DESC, created_at DESC, id DESC
            LIMIT 1",
            new { id, at },
            session.Transaction,
            cancellationToken: ct));
        if (ends.FirstOrDefault() != default)
            contract.EffectiveTo = ends.First();

        // Service additions are visible only from their effective date.
        contract.Services = (await conn.QueryAsync<ContractService>(new CommandDefinition(@"
            SELECT service_code AS ServiceCode, mandatory
            FROM contract.contract_service
            WHERE contract_id = @id AND (valid_from IS NULL OR valid_from <= @at)
            ORDER BY service_code",
            new { id, at },
            session.Transaction,
            cancellationToken: ct))).ToList();

        return contract;
    }
}
