using System.Threading.RateLimiting;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

using PortFlow.ESign.Api;
using PortFlow.ESign.Application;
using PortFlow.ESign.Infrastructure;
using PortFlow.Shared.Outbox;
using PortFlow.Shared.Scheduling;
using PortFlow.Shared.Security;
using PortFlow.Workflow.Api.Events;

namespace PortFlow.ESign;

public static class ESignModule
{
    public static WebApplicationBuilder AddPortFlowESign(this WebApplicationBuilder builder)
    {
        var services = builder.Services;
        services.AddOptions<SigningOptions>().BindConfiguration("Portflow:ESign")
            // Array binding appends to initialized defaults. An explicit list must replace them.
            .Configure(o =>
            {
                var configured = builder.Configuration.GetSection("Portflow:ESign:DocumentTypes").Get<string[]>();
                if (configured is not null) o.DocumentTypes = configured;
            })
            .Validate(o => o.Provider == "simulator" && Uri.TryCreate(o.BaseUrl, UriKind.Absolute, out _) && o.MaxAttempts is >= 1 and <= 20
                && o.DocumentTypes.Length > 0 && o.DocumentTypes.All(t => !string.IsNullOrWhiteSpace(t))
                && o.DocumentTypes.Distinct().Count() == o.DocumentTypes.Length
                && o.BaseDelay > TimeSpan.Zero && o.MaxDelay >= o.BaseDelay && o.SendLease > TimeSpan.FromSeconds(30) && o.SessionTtl > TimeSpan.Zero, "Invalid E-Sign settings")
            .ValidateOnStart();
        services.AddScoped<SigningRepository>(); services.AddScoped<SigningFileStore>(); services.AddScoped<SigningHandlers>();
        services.AddSingleton<SigningTelemetry>();
        services.AddHttpClient("esign-health", http => http.Timeout = TimeSpan.FromSeconds(2))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddHealthChecks().AddCheck<SigningHealthCheck>("esign");
        services.AddScoped<SigningService>(); services.AddScoped<ISigningService>(sp => sp.GetRequiredService<SigningService>());
        services.AddScoped<ISmsSender, SimulatorSmsSender>();
        services.AddScoped<SigningOtpService>();
        services.AddScoped<ISigningOtpGuard>(sp => sp.GetRequiredService<SigningOtpService>());
        services.AddHttpClient<IESignProvider, SimulatorProvider>(http => http.Timeout = TimeSpan.FromSeconds(15))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddScheduledJob<SigningSender>(); services.AddScheduledJob<SigningWebhookWorker>(); services.AddScheduledJob<SigningReconciler>();
        services.AddScheduledJob<SigningMetricsCollector>();
        services.AddDomainEventListener<DocumentApproved, ApprovedSigningListener>();
        services.AddControllers().AddApplicationPart(typeof(ESignModule).Assembly);
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = 429; o.AddPolicy("esign-webhook", context => RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions { PermitLimit = 50, Window = TimeSpan.FromSeconds(1), QueueLimit = 0 }));
        });
        services.AddHostedService<ValidateSigningHandlers>();
        return builder;
    }
    private sealed class ValidateSigningHandlers(IServiceScopeFactory scopes,IOptions<SigningOptions> options) : IHostedService
    {
        public async Task StartAsync(CancellationToken ct) { await using var scope = scopes.CreateAsyncScope(); scope.ServiceProvider.GetRequiredService<SigningHandlers>().Validate(options.Value.DocumentTypes); }
        public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
    }
}
