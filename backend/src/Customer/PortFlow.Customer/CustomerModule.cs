using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using PortFlow.Customer.Api;
using PortFlow.Customer.Application;
using PortFlow.Customer.Infrastructure;
using PortFlow.Identity.Api;
using Dapper;

using PortFlow.Shared.Persistence;

namespace PortFlow.Customer;

public static class CustomerModule
{
    public static WebApplicationBuilder AddPortFlowCustomer(this WebApplicationBuilder builder)
    {
        var services = builder.Services;
        services.AddPortFlowDbContext<CustomerDbContext>();
        services.AddSingleton<IConstraintErrorMapping, CustomerConstraintMapping>();
        services.AddScoped<CustomerReadRepository>();
        services.AddScoped<CustomerCodeGenerator>();
        services.AddScoped<CustomerHistory>();
        services.AddScoped<ICustomerAccess, CustomerAccess>();
        services.AddScoped<CustomerService>();
        services.AddScoped<CustomerQueryService>();
        services.AddScoped<CustomerQuery>();
        services.AddScoped<ICustomerQuery>(sp => sp.GetRequiredService<CustomerQueryService>());
        services.AddScoped<IScopeResolver>(sp => sp.GetRequiredService<CustomerQueryService>());
        services.AddScoped<CustomerOverviewQuery>();
        services.AddOptions<CustomerOverviewOptions>().BindConfiguration("Portflow:Customer:Overview")
            .Validate(o => o.BranchTimeout > TimeSpan.Zero && o.BranchTimeout <= TimeSpan.FromSeconds(30),
                "Customer overview timeout must be between 0 and 30 seconds").ValidateOnStart();
        services.AddControllers().AddApplicationPart(typeof(CustomerModule).Assembly);
        return builder;
    }
}
public sealed class CustomerQuery(DbSession session)
{
    public async Task<IReadOnlyList<CustomerTarget>> SearchAsync(string? q, Guid? department, CancellationToken ct = default)
    {
        var conn = await session.OpenAsync(ct);
        var rows = await conn.QueryAsync<CustomerTarget>(new CommandDefinition(@"
            SELECT id, code, name, status, owner_department_id AS OwnerDepartmentId
            FROM customer.customer
            WHERE status = 'ACTIVE'
              AND (@department::uuid IS NULL OR owner_department_id = @department)
              AND (code ILIKE @search OR name ILIKE @search OR tax_code ILIKE @search)
            ORDER BY name
            LIMIT 20",
            new { department, search = $"%{q}%" },
            session.Transaction,
            cancellationToken: ct));
        return rows.ToList();
    }

    public async Task<CustomerTarget?> FindAsync(Guid id, CancellationToken ct = default)
    {
        var conn = await session.OpenAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<CustomerTarget>(new CommandDefinition(@"
            SELECT id, code, name, status, owner_department_id AS OwnerDepartmentId
            FROM customer.customer
            WHERE id = @id",
            new { id },
            session.Transaction,
            cancellationToken: ct));
    }
}
