using System.Diagnostics;
using System.Text.Json;
using PortFlow.Tests.Support;
using PortFlow.Tests.Support.Security;
using Xunit.Abstractions;

namespace PortFlow.Tests.Customer;

/// <summary>Explicit opt-in: PORTFLOW_CUSTOMER_PERF=1. Uses only disposable Testcontainers databases.</summary>
[Trait("Category", "CustomerPerformance")]
public sealed class CustomerPerformanceTests(IntegrationFixture fixture, ITestOutputHelper output) : CustomerIntegrationTest(fixture)
{
    [CustomerPerformanceFact]
    public async Task List_100k_customers_stays_below_500ms()
    {
        var sql = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "db", "performance", "customer_100k.sql"));
        await ExecuteAsync(sql);
        Assert.True(await CountAsync("SELECT count(*) FROM customer.customer") >= 100000);
        var scenarios = new[]
        {
            ("department-first", SeedUser.SALES01, "?page=0&size=20"),
            ("all-first", SeedUser.DIRECTOR, "?page=0&size=20"),
            ("department-status", SeedUser.SALES01, "?status=ACTIVE&page=0&size=50"),
            ("name-search", SeedUser.SALES01, "?q=Logistics%200123&size=20"),
            ("code-search", SeedUser.SALES01, "?q=KH71234&size=20"),
            ("tax-search", SeedUser.SALES01, "?q=880001234&size=20"),
            ("all-deep-page", SeedUser.DIRECTOR, "?page=4000&size=20"),
        };
        var report = new List<object>();
        foreach (var (name, user, query) in scenarios)
        {
            var client = ClientAs(user);
            for (var i = 0; i < 3; i++)
            {
                using var warmup = await client.GetAsync("/api/v1/customers" + query);
                warmup.EnsureSuccessStatusCode();
            }
            var times = new List<double>();
            for (var i = 0; i < 20; i++)
            {
                var stopwatch = Stopwatch.StartNew();
                using var response = await client.GetAsync("/api/v1/customers" + query);
                await response.Content.ReadAsByteArrayAsync();
                stopwatch.Stop();
                response.EnsureSuccessStatusCode();
                times.Add(stopwatch.Elapsed.TotalMilliseconds);
            }
            times.Sort();
            var p50 = times[9];
            var p95 = times[18];
            var max = times[^1];
            output.WriteLine($"{name}: p50={p50:F1}ms p95={p95:F1}ms max={max:F1}ms (n=20, warmups=3)");
            report.Add(new { scenario = name, samples = times.Count, p50Ms = p50, p95Ms = p95, maxMs = max });
        }
        var reportJson = JsonSerializer.Serialize(new
        {
            measuredAtUtc = DateTimeOffset.UtcNow, records = await CountAsync("SELECT count(*) FROM customer.customer"),
            environment = ".NET 10 TestServer HTTP + PostgreSQL 17 Testcontainers; sequential requests; warm cache",
            logicalProcessors = Environment.ProcessorCount, scenarios = report,
        }, new JsonSerializerOptions { WriteIndented = true });
        var reportPath = Path.Combine(AppContext.BaseDirectory, "customer-performance.json");
        await File.WriteAllTextAsync(reportPath, reportJson);
        output.WriteLine("Report: " + reportPath);
        using var document = JsonDocument.Parse(reportJson);
        foreach (var scenario in document.RootElement.GetProperty("scenarios").EnumerateArray())
            Assert.True(scenario.GetProperty("maxMs").GetDouble() < 500, "500ms target exceeded: " + scenario);
    }
}

public sealed class CustomerPerformanceFactAttribute : FactAttribute
{
    public CustomerPerformanceFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("PORTFLOW_CUSTOMER_PERF") != "1")
            Skip = "Set PORTFLOW_CUSTOMER_PERF=1 to seed and measure 100,000 customers in disposable PostgreSQL.";
    }
}
