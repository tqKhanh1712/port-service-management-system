using Dapper;

using Microsoft.EntityFrameworkCore;

using PortFlow.Contract.Domain;
using PortFlow.Identity.Api;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Persistence;

namespace PortFlow.Contract.Infrastructure;

public sealed class ContractNumberGenerator(DbSession session)
{
    public async Task<string> NextAsync(int year, CancellationToken ct)
    {
        var conn = await session.OpenAsync(ct);
        var n = await conn.QuerySingleAsync<int>(new CommandDefinition("INSERT INTO contract.number_sequence(kind,year,last_value) VALUES ('CONTRACT',@year,1) ON CONFLICT(kind,year) DO UPDATE SET last_value=contract.number_sequence.last_value+1 RETURNING last_value", new { year }, session.Transaction, cancellationToken: ct));
        return $"HD-{year}-{n:D4}";
    }
}

public sealed class ContractConstraintErrorMapping : IConstraintErrorMapping
{
    public IReadOnlyDictionary<string, IErrorCode> Mappings { get; } = new Dictionary<string, IErrorCode>
    {
        ["ck_contract_dates"] = ContractErrorCode.CTR_INVALID_DATE_RANGE,
        ["ck_cancel_reason"] = ContractErrorCode.CTR_CANCEL_REASON_REQUIRED,
        ["uq_contract_service"] = ContractErrorCode.CTR_INVALID_STATE,
        ["uq_contract_version"] = ContractErrorCode.CTR_VERSION_CONFLICT,
        ["uq_addendum_pending_extension"] = AddendumErrorCode.ADD_EXTENSION_PENDING,
        ["uq_addendum_seq"] = AddendumErrorCode.ADD_INVALID_STATE,
        ["uq_addendum_date_type"] = AddendumErrorCode.ADD_INVALID_STATE,
        ["uq_contract_terms_sequence"] = ContractErrorCode.CTR_VERSION_CONFLICT,
        ["ex_active_period_overlap"] = ContractErrorCode.CTR_INVALID_STATE
    };
}

public sealed class ContractScopeResolver(ContractReadRepository reads) : IScopeResolver
{
    public string ResourceType => "CONTRACT";

    public async Task<Guid?> OwnerDepartmentOfAsync(Guid id, CancellationToken ct) => (await reads.SummaryAsync(id, ct))?.OwnerDepartmentId;
}

public sealed class AddendumScopeResolver(ContractDbContext db) : IScopeResolver
{
    public string ResourceType => "ADDENDUM";

    public async Task<Guid?> OwnerDepartmentOfAsync(Guid id, CancellationToken ct) => await (
        from a in db.Addenda
        join c in db.Contracts on a.ContractId equals c.Id
        where a.Id == id
        select (Guid?)c.OwnerDepartmentId).FirstOrDefaultAsync(ct);
}