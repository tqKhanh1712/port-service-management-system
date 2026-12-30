using Dapper;
using Microsoft.Extensions.DependencyInjection;
using PortFlow.Contract.Api;
using PortFlow.Identity.Api;
using PortFlow.Pricing.Api;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Security;
using PortFlow.Shared.Time;
using PortFlow.Shared.Web;

namespace PortFlow.Pricing.Infrastructure;

/// <summary>Own-schema queries, including price lists attached to the customer's visible contracts.</summary>
public sealed class PriceListCustomerQuery(DbSession session, IDataScopeQuery scopes, IContractQuery contracts,
    IBusinessClock clock) : IPriceListQuery
{
    private const string Columns = "id, code, service_type AS ServiceType, name, list_version AS version, status, valid_from AS ValidFrom, valid_to AS ValidTo, currency";
    private const string Where = """
        ((scope = 'CUSTOMER' AND scope_id = @customerId) OR (scope = 'CONTRACT' AND scope_id = ANY(@contractIds)))
        AND (@department IS NULL OR owner_department_id = @department)
        """;

    public async Task<CustomerPriceLists> OverviewByCustomerAsync(Guid customerId, ICurrentUser actor, CancellationToken ct = default)
    {
        var args = await ArgumentsAsync(customerId, actor, ct);
        args.Add("today", clock.Today());
        var connection = await session.OpenAsync(ct);
        var rows = await connection.QueryAsync<CustomerPriceList>(new CommandDefinition(
            "SELECT " + Columns + " FROM pricing.price_list WHERE " + Where
            + " AND status = 'EFFECTIVE' AND valid_from <= @today AND (valid_to IS NULL OR valid_to >= @today)"
            + " ORDER BY valid_from DESC, id DESC", args, session.Transaction, cancellationToken: ct));
        return new(rows.ToList());
    }

    public async Task<PageResponse<CustomerPriceList>> ListByCustomerAsync(Guid customerId, ICurrentUser actor, int page, int size, CancellationToken ct = default)
    {
        if (page < 0 || size is < 1 or > 100 || (long)page * size > int.MaxValue)
            throw new DomainException(SysErrorCode.SYS_VALIDATION, "Invalid pagination");
        var args = await ArgumentsAsync(customerId, actor, ct);
        args.Add("size", size);
        args.Add("offset", (long)page * size);
        var connection = await session.OpenAsync(ct);
        using var results = await connection.QueryMultipleAsync(new CommandDefinition($"""
            SELECT count(*) FROM pricing.price_list WHERE {Where};
            SELECT {Columns} FROM pricing.price_list WHERE {Where} ORDER BY valid_from DESC, id DESC LIMIT @size OFFSET @offset;
            """, args, session.Transaction, cancellationToken: ct));
        var total = await results.ReadSingleAsync<long>();
        return new((await results.ReadAsync<CustomerPriceList>()).ToList(), total, page, size);
    }

    private async Task<DynamicParameters> ArgumentsAsync(Guid customerId, ICurrentUser actor, CancellationToken ct)
    {
        if (!actor.Permissions.Contains(Permission.PRICE_LIST_READ))
            throw new DomainException(new ErrorCode("AUTH_FORBIDDEN", System.Net.HttpStatusCode.Forbidden, "PriceList.Read is required"));
        var department = await scopes.DepartmentFilterAsync(actor, ct);
        var contractIds = actor.Permissions.Contains(Permission.CONTRACT_READ)
            ? (await contracts.IdsByCustomerAsync(customerId, actor, ct)).ToArray() : [];
        var parameters = new DynamicParameters(new { customerId, contractIds });
        parameters.Add("department", department, System.Data.DbType.Guid);
        return parameters;
    }
}

public static class PriceListCustomerQueriesRegistration
{
    public static IServiceCollection AddPriceListCustomerQueries(this IServiceCollection services) {
        services.AddScoped<IPriceListQuery, PriceListCustomerQuery>();
        return services;
    }
}
