using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NodaTime;
using PortFlow.Billing.Api;
using PortFlow.Contract.Api;
using PortFlow.Customer.Api;
using PortFlow.Identity.Api;
using PortFlow.Pricing.Api;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Security;
using PortFlow.Shared.Time;

namespace PortFlow.Customer.Application;

public sealed class CustomerOverviewOptions
{
    public TimeSpan BranchTimeout { get; set; } = TimeSpan.FromSeconds(2);
}
public sealed record CustomerOverviewAlert(string Code, string DocumentType, Guid DocumentId, string Reference,
    LocalDate DueDate, long DaysLeft);
public sealed record CustomerOverview(CustomerSnapshot Customer, CustomerContracts? Contracts,
    CustomerPriceLists? PriceLists, CustomerPaymentSheets? PaymentSheets, IReadOnlyList<string> Warnings,
    IReadOnlyList<CustomerOverviewAlert>? Alerts = null);

/// <summary>Each branch gets a separate DI scope/DbSession. Actor is passed explicitly, never inferred as SystemUser.</summary>
public sealed class CustomerOverviewQuery(ICustomerAccess access, IServiceScopeFactory scopes, IBusinessClock clock,
    IOptions<CustomerOverviewOptions> options, ILogger<CustomerOverviewQuery> logger)
{
    public async Task<CustomerOverview> GetAsync(Guid id, ICurrentUser actor, CancellationToken ct)
    {
        var customer = await access.GetAsync(actor, id, ct);
        var contracts = BranchAsync<IContractQuery, CustomerContracts>(actor, Permission.CONTRACT_READ, "contracts",
            (q, token) => q.OverviewByCustomerAsync(id, actor, token), ct);
        var prices = BranchAsync<IPriceListQuery, CustomerPriceLists>(actor, Permission.PRICE_LIST_READ, "priceLists",
            (q, token) => q.OverviewByCustomerAsync(id, actor, token), ct);
        var payments = BranchAsync<IPaymentSheetQuery, CustomerPaymentSheets>(actor, Permission.PAYMENT_SHEET_READ, "paymentSheets",
            (q, token) => q.OverviewByCustomerAsync(id, actor, token), ct);
        await Task.WhenAll(contracts, prices, payments);
        ct.ThrowIfCancellationRequested();
        var warnings = new[] { contracts.Result.Warning, prices.Result.Warning, payments.Result.Warning }
            .OfType<string>().ToList();
        var today = clock.Today();
        var alerts = contracts.Result.Value?.ExpiringSoon.Select(c => new CustomerOverviewAlert(
            "CONTRACT_EXPIRING", "CONTRACT", c.Id, c.Number, c.EffectiveTo,
            Period.Between(today, c.EffectiveTo, PeriodUnits.Days).Days)).ToList() ?? [];
        warnings.AddRange(alerts.Select(a => $"Hợp đồng {a.Reference} hết hạn trong {a.DaysLeft} ngày"));
        return new(customer, contracts.Result.Value, prices.Result.Value, payments.Result.Value, warnings, alerts);
    }

    private async Task<BranchResult<T>> BranchAsync<TQuery, T>(ICurrentUser actor, string permission, string name,
        Func<TQuery, CancellationToken, Task<T>> query, CancellationToken ct) where T : class where TQuery : class
    {
        if (!actor.Permissions.Contains(permission)) return new(null, $"{name}: FORBIDDEN");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(options.Value.BranchTimeout);
        // The operation owns its scope, even if a provider does not honor cancellation immediately.
        // WaitAsync bounds the HTTP response; the operation disposes its scope when it actually ends.
        var operation = RunInScopeAsync<TQuery, T>(query, timeout.Token);
        try { return new(await operation.WaitAsync(timeout.Token), null); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Observe(operation);
            return new(null, $"{name}: TIMEOUT");
        }
        catch (OperationCanceledException) { Observe(operation); throw; }
        catch (Exception ex)
        {
            logger.LogWarning("Customer overview branch {Branch} unavailable ({ErrorType})", name, ex.GetType().Name);
            return new(null, $"{name}: UNAVAILABLE");
        }
    }

    private async Task<T> RunInScopeAsync<TQuery, T>(Func<TQuery, CancellationToken, Task<T>> query, CancellationToken ct)
        where TQuery : class
    {
        await using var scope = scopes.CreateAsyncScope();
        var provider = scope.ServiceProvider.GetService<TQuery>()
            ?? throw new InvalidOperationException($"{typeof(TQuery).Name} has not been registered");
        return await query(provider, ct);
    }

    private static void Observe(Task task) => _ = task.ContinueWith(t => _ = t.Exception,
        CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    private sealed record BranchResult<T>(T? Value, string? Warning);
}
