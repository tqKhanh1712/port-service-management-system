using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PortFlow.Shared.Audit;
using PortFlow.Tests.Support;
using PortFlow.Tests.Support.Security;
using PortFlow.Tests.Volume;

namespace PortFlow.Tests.Audit;

public sealed class AuditIntegrationTests(IntegrationFixture fixture) : VolumeScenario(fixture)
{
    // Lets a test change history the way a database administrator could: triggers are off for this batch only.
    private Task BypassTriggersAsync(string sql, object? args = null) =>
        ExecuteAsync($"SET LOCAL session_replication_role = replica; {sql}", args);

    private async Task<JsonElement> VerifyAsync() => await OkAsync(await PostAsync(SeedUser.ADMIN, "/api/v1/audit/verify-chain",
        new { from = DateTimeOffset.UtcNow.AddDays(-1), to = DateTimeOffset.UtcNow.AddMinutes(5) }));

    private Task<long> EntryAsync(Guid period, string action) => ScalarAsync<long>(
        "SELECT id FROM audit.audit_entry WHERE root_id = @period AND action = @action", new { period, action });

    [Fact]
    public async Task Entries_cannot_be_updated_or_deleted()
    {
        var id = await EntryAsync(await LockedPeriodAsync(), "PERIOD_LOCKED");

        foreach (var sql in new[] { "UPDATE audit.audit_entry SET note = 'x' WHERE id = @id", "DELETE FROM audit.audit_entry WHERE id = @id" })
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(sql, new { id }));
            Assert.Contains("append-only", error.MessageText);
        }
    }

    [Fact]
    public async Task Verification_names_the_entry_that_was_altered()
    {
        var period = await LockedPeriodAsync();
        var id = await EntryAsync(period, "PERIOD_LOCKED");
        await OkAsync(await ReopenAsync(period));
        Assert.True((await VerifyAsync()).GetProperty("valid").GetBoolean());
        var note = await ScalarAsync<string>("SELECT note FROM audit.audit_entry WHERE id = @id", new { id });

        await BypassTriggersAsync("UPDATE audit.audit_entry SET note = 'changed' WHERE id = @id", new { id });
        try
        {
            var result = await VerifyAsync();
            Assert.False(result.GetProperty("valid").GetBoolean());
            Assert.Equal(id, result.GetProperty("firstBrokenId").GetInt64());
        }
        finally
        {
            await BypassTriggersAsync("UPDATE audit.audit_entry SET note = @note WHERE id = @id", new { id, note });
        }
        Assert.True((await VerifyAsync()).GetProperty("valid").GetBoolean());
    }

    [Theory]
    [InlineData("PERIOD_CREATED")] // from the middle of the chain
    [InlineData("PERIOD_REOPENED")] // the newest entry
    public async Task Verification_detects_a_deleted_entry(string action)
    {
        var period = await LockedPeriodAsync();
        await OkAsync(await ReopenAsync(period));
        var id = await EntryAsync(period, action);

        await BypassTriggersAsync("""
            CREATE TABLE audit.removed AS SELECT * FROM audit.audit_entry WHERE id = @id;
            DELETE FROM audit.audit_entry WHERE id = @id
            """, new { id });
        try
        {
            Assert.False((await VerifyAsync()).GetProperty("valid").GetBoolean());
        }
        finally
        {
            await BypassTriggersAsync("INSERT INTO audit.audit_entry SELECT * FROM audit.removed; DROP TABLE audit.removed");
        }
        Assert.True((await VerifyAsync()).GetProperty("valid").GetBoolean());
    }

    [Fact]
    public async Task Chain_stays_valid_when_many_changes_are_written_at_once()
    {
        var contracts = new List<Guid>();
        for (var i = 0; i < 10; i++) contracts.Add(await ActiveContractAsync());

        var responses = await Task.WhenAll(contracts.Select(x => CreatePeriodAsync(x)));

        Assert.All(responses, x => Assert.True(x.IsSuccessStatusCode));
        Assert.True((await VerifyAsync()).GetProperty("valid").GetBoolean());
    }

    [Fact]
    public async Task Rejected_change_leaves_no_entry()
    {
        var period = await OpenPeriodAsync();
        await OkAsync(await RecordAsync(period, 5, "REQUEST"));

        await RejectedAsync(await LockAsync(period), HttpStatusCode.Conflict, "VOL_PENDING_RECORDS");

        Assert.Equal(0, await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE root_id = @period AND action = 'PERIOD_LOCKED'", new { period }));
    }

    [Fact]
    public async Task Event_delivered_twice_is_recorded_once()
    {
        var eventId = Guid.NewGuid();
        for (var delivery = 0; delivery < 2; delivery++)
        {
            await using var scope = Fixture.App.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IAuditAppender>().AppendAsync(new(AuditKind.BUSINESS, null, "Hệ thống",
                "CONTRACT", Guid.NewGuid(), "CONTRACT", Guid.NewGuid(), "CONTRACT_ACTIVATED", SourceEventId: eventId));
        }

        Assert.Equal(1, await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE payload->>'sourceEventId' = @id", new { id = eventId.ToString() }));
    }

    [Fact]
    public async Task Search_is_limited_to_what_each_role_may_see()
    {
        await LockedPeriodAsync();

        Assert.Equal(HttpStatusCode.Forbidden, (await ClientAs(SeedUser.OPS01).GetAsync("/api/v1/audit")).StatusCode);
        var page = await OkAsync(await ClientAs(SeedUser.OPSLEAD).GetAsync("/api/v1/audit?size=200"));
        var types = page.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("entityType").GetString()).Distinct().ToArray();
        Assert.Contains("VOLUME_PERIOD", types);
        Assert.Subset(new HashSet<string?> { "VOLUME_PERIOD", "VOLUME_RECORD", "VOLUME_IMPORT", "CONTRACT" }, types.ToHashSet());
        Assert.Equal(HttpStatusCode.Forbidden,
            (await PostAsync(SeedUser.DIRECTOR, "/api/v1/audit/verify-chain", new { from = DateTimeOffset.UtcNow, to = DateTimeOffset.UtcNow })).StatusCode);
    }

    [Fact]
    public async Task Export_by_date_hides_what_search_hides()
    {
        // A refused request writes an administrator-only entry.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await PostAsync(SeedUser.OPS01, "/api/v1/audit/verify-chain", new { })).StatusCode);
        var range = $"from={Uri.EscapeDataString(DateTimeOffset.UtcNow.AddDays(-1).ToString("O"))}&to={Uri.EscapeDataString(DateTimeOffset.UtcNow.AddDays(1).ToString("O"))}";

        Assert.Contains("HTTP_REQUEST", await ClientAs(SeedUser.ADMIN).GetStringAsync($"/api/v1/audit/export?{range}"));
        Assert.DoesNotContain("HTTP_REQUEST", await ClientAs(SeedUser.DIRECTOR).GetStringAsync($"/api/v1/audit/export?{range}"));
    }
}
