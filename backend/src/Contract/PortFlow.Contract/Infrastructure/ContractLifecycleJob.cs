using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using PortFlow.Contract.Api;
using PortFlow.Shared.Scheduling;
using PortFlow.Shared.Time;

namespace PortFlow.Contract.Infrastructure;

public sealed class ContractLifecycleJob(IServiceScopeFactory scopes, IBusinessClock clock, IConfiguration config, ILogger<ContractLifecycleJob> log) : IScheduledJob
{
    public string Name => "contract-lifecycle";
    public JobSchedule Schedule => JobSchedule.ByCron(config["Portflow:Contract:LifecycleCron"] ?? "0 5 0 * * *", TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh"));

    public async Task RunAsync(CancellationToken ct)
    {
        var today = clock.Today();
        await using var queryScope = scopes.CreateAsyncScope();
        var query = queryScope.ServiceProvider.GetRequiredService<IContractLifecycleService>();
        await Drain(query.FindDueAddendaAsync, 0);
        await Drain(query.FindDueForActivationAsync, 1);
        await Drain(query.FindDueForExpiryAsync, 2);
        async Task Drain(Func<NodaTime.LocalDate, int, CancellationToken, Task<IReadOnlyList<Guid>>> fetch, int action)
        {
            var seen = new HashSet<Guid>();
            var started = System.Diagnostics.Stopwatch.StartNew();
            while (started.Elapsed < TimeSpan.FromMinutes(1))
            {
                var ids = (await fetch(today, 200 + seen.Count, ct)).Where(id => !seen.Contains(id)).Take(200).ToList();
                if (ids.Count == 0) return;
                foreach (var id in ids)
                {
                    ct.ThrowIfCancellationRequested();
                    seen.Add(id); // Failed/no-op IDs cannot starve later batches in this run.
                    try
                    {
                        await using var scope = scopes.CreateAsyncScope();
                        var service = scope.ServiceProvider.GetRequiredService<IContractLifecycleService>();
                        if (action == 0) await service.ApplyAddendumAsync(id, today, ct);
                        else if (action == 1) await service.ActivateAsync(id, today, ct);
                        else await service.ExpireAsync(id, today, ct);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    { log.LogWarning(ex, "Failed contract lifecycle action {Action} for {Id}", action, id); }
                }
            }
        }
    }
}