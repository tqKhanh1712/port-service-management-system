using System.Diagnostics.Metrics;

using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

using PortFlow.Shared.Config;

namespace PortFlow.ESign.Infrastructure;

public sealed class SigningTelemetry(PortFlowMetrics metrics)
{
    private long[] sessionCounts = new long[Statuses.Length];
    public static readonly string[] Statuses = ["PENDING_SEND","SENDING","PENDING_MANUAL_RETRY","IN_PROGRESS","SIGNED","FAILED","CANCELLED","EXPIRED"];
    private ObservableGauge<long>? sessions;
    public void SetSessions(IReadOnlyDictionary<string,long> counts)
    {
        Interlocked.Exchange(ref sessionCounts,Statuses.Select(s=>counts.GetValueOrDefault(s)).ToArray());
        sessions ??= metrics.Meter.CreateObservableGauge("esign.sessions",()=>
        {
            var snapshot=Volatile.Read(ref sessionCounts);
            return Statuses.Select((s,i)=>new Measurement<long>(snapshot[i],new KeyValuePair<string,object?>("status",s)));
        });
    }
    public Counter<long> Webhooks { get; } = metrics.Meter.CreateCounter<long>("esign.webhook");
    public Counter<long> SendAttempts { get; } = metrics.Meter.CreateCounter<long>("esign.send.attempts");
    public Counter<long> SendFailures { get; } = metrics.Meter.CreateCounter<long>("esign.send.failures");
    public Counter<long> WebhookRetries { get; } = metrics.Meter.CreateCounter<long>("esign.webhook.retries");
    public Counter<long> Transitions { get; } = metrics.Meter.CreateCounter<long>("esign.transitions");
}

public sealed class SigningHealthCheck(IHttpClientFactory clients, IOptions<SigningOptions> options) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        var o = options.Value;
        if (o.ApiKey.Length < 16 || o.WebhookSecret.Length < 32) return HealthCheckResult.Degraded("E-Sign credentials are not configured");
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, o.BaseUrl.TrimEnd('/') + "/health");
            request.Headers.Add("X-Api-Key", o.ApiKey);
            using var response = await clients.CreateClient("esign-health").SendAsync(request, ct);
            return response.IsSuccessStatusCode ? HealthCheckResult.Healthy() : HealthCheckResult.Degraded("E-Sign provider unavailable");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return HealthCheckResult.Degraded("E-Sign provider unavailable; durable queue remains available"); }
    }
}
