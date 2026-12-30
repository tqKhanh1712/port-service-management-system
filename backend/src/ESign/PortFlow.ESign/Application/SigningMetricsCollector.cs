using Dapper;
using PortFlow.ESign.Infrastructure;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Scheduling;

namespace PortFlow.ESign.Application;

// Database sampling is a background job, never blocking a Prometheus scrape.
public sealed class SigningMetricsCollector(DbSession db,SigningTelemetry telemetry) : IScheduledJob
{
    public string Name => "esign.metrics";
    public JobSchedule Schedule => JobSchedule.WithFixedDelay(TimeSpan.FromSeconds(30));
    public async Task RunAsync(CancellationToken ct)
    {
        var rows=await (await db.OpenAsync(ct)).QueryAsync<CountRow>(new CommandDefinition(
            "SELECT status,count(*) AS Total FROM esign.signing_session GROUP BY status",cancellationToken:ct));
        telemetry.SetSessions(rows.ToDictionary(r=>r.Status,r=>r.Total));
    }
    private sealed record CountRow(string Status,long Total);
}
