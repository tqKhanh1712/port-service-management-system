using Dapper;

using Microsoft.Extensions.DependencyInjection;

using PortFlow.Contract.Api;
using PortFlow.Identity.Api;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Security;
using PortFlow.Shared.Time;
using PortFlow.Shared.Web;

namespace PortFlow.Contract.Infrastructure;

/// <summary>F04 read API for Customer 360°. Owns all access to the contract schema.</summary>
public sealed class ContractCustomerQuery(DbSession session, IDataScopeQuery scopes, IBusinessClock clock)
{
    private const string Columns = "id, number, title, status, effective_from AS EffectiveFrom, effective_to AS EffectiveTo";
    private const string Where = "customer_id = @customerId AND (@department IS NULL OR owner_department_id = @department)";

    public async Task<CustomerContracts> OverviewByCustomerAsync(Guid customerId, ICurrentUser actor, CancellationToken ct = default)
    {
        RequireRead(actor);
        var department = await scopes.DepartmentFilterAsync(actor, ct);
        var connection = await session.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var parameters = new { customerId, department, today = clock.Today(), until = clock.Today().PlusDays(30) };
        using var results = await connection.QueryMultipleAsync(new CommandDefinition($"""
            SELECT status, count(*) AS count FROM contract.contract WHERE {Where} GROUP BY status;
            SELECT {Columns} FROM contract.contract WHERE {Where} ORDER BY created_at DESC, id DESC LIMIT 10;
            SELECT {Columns} FROM contract.contract WHERE {Where} AND status = 'ACTIVE'
                AND effective_to BETWEEN @today AND @until ORDER BY effective_to, id;
            """, parameters, transaction, cancellationToken: ct));
        var counts = (await results.ReadAsync<StatusCount>()).ToDictionary(r => r.Status, r => r.Count);
        var items = (await results.ReadAsync<CustomerContract>()).ToList();
        var expiring = (await results.ReadAsync<CustomerContract>()).ToList();
        await transaction.CommitAsync(ct);
        return new(counts.Values.Sum(), counts, items, expiring);
    }

    public async Task<PageResponse<CustomerContract>> ListByCustomerAsync(Guid customerId, ICurrentUser actor, int page, int size, CancellationToken ct = default)
    {
        RequireRead(actor);
        if (page < 0 || size is < 1 or > 100 || (long)page * size > int.MaxValue)
            throw new DomainException(SysErrorCode.SYS_VALIDATION, "Invalid pagination");
        var department = await scopes.DepartmentFilterAsync(actor, ct);
        var connection = await session.OpenAsync(ct);
        using var results = await connection.QueryMultipleAsync(new CommandDefinition($"""
            SELECT count(*) FROM contract.contract WHERE {Where};
            SELECT {Columns} FROM contract.contract WHERE {Where} ORDER BY created_at DESC, id DESC LIMIT @size OFFSET @offset;
            """, new { customerId, department, size, offset = (long)page * size }, session.Transaction, cancellationToken: ct));
        var total = await results.ReadSingleAsync<long>();
        return new((await results.ReadAsync<CustomerContract>()).ToList(), total, page, size);
    }

    public async Task<IReadOnlyList<Guid>> IdsByCustomerAsync(Guid customerId, ICurrentUser actor, CancellationToken ct = default)
    {
        RequireRead(actor);
        var department = await scopes.DepartmentFilterAsync(actor, ct);
        var connection = await session.OpenAsync(ct);
        return (await connection.QueryAsync<Guid>(new CommandDefinition(
            "SELECT id FROM contract.contract WHERE " + Where, new { customerId, department }, session.Transaction,
            cancellationToken: ct))).ToList();
    }

    private static void RequireRead(ICurrentUser actor)
    {
        if (!actor.Permissions.Contains(Permission.CONTRACT_READ))
            throw new DomainException(new ErrorCode("AUTH_FORBIDDEN", System.Net.HttpStatusCode.Forbidden, "Contract.Read is required"));
    }
    private sealed record StatusCount(string Status, long Count);
}

public static class ContractCustomerQueriesRegistration
{
    public static IServiceCollection AddContractCustomerQueries(this IServiceCollection services) =>
        services.AddScoped<ContractCustomerQuery>().AddScoped<ContractCustomerGuard>();
}
