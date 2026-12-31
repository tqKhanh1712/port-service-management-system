using System.Net;
using Npgsql;
using PortFlow.Tests.Support;
using PortFlow.Tests.Support.Security;

namespace PortFlow.Tests.Volume;

public sealed class VolumeIntegrationTests(IntegrationFixture fixture) : VolumeScenario(fixture)
{
    private const string Header = "serviceCode,occurredOn,quantity,uom,reference\n";

    private Task<long> RecordsAsync(Guid period) =>
        CountAsync("SELECT count(*) FROM volume.volume_record WHERE period_id = @period", new { period });

    [Fact]
    public async Task Period_is_locked_only_after_requested_and_actual_quantities_are_reconciled()
    {
        var period = await OpenPeriodAsync();
        await OkAsync(await RecordAsync(period, 10, "REQUEST"));
        var request = await ScalarAsync<Guid>("SELECT id FROM volume.volume_record WHERE period_id = @period", new { period });
        await OkAsync(await RecordAsync(period, 8, parent: request));

        await RejectedAsync(await LockAsync(period), HttpStatusCode.Conflict, "VOL_PENDING_RECORDS");
        await OkAsync(await PostAsync(SeedUser.OPSLEAD, $"{Periods}/{period}/records:confirm", new { all = true }));
        var locked = await OkAsync(await LockAsync(period));

        Assert.Equal("LOCKED", locked.GetProperty("status").GetString());
        Assert.Equal(1, locked.GetProperty("lockSeq").GetInt32());
        Assert.Equal(64, locked.GetProperty("signatureHash").GetString()!.Length);
        // Only what the port handled is billable, not what the customer asked for.
        var summary = await OkAsync(await ClientAs(SeedUser.OPSLEAD).GetAsync($"{Periods}/{period}/summary"));
        Assert.Equal(8, Assert.Single(summary.GetProperty("services").EnumerateArray()).GetProperty("total").GetDecimal());
    }

    [Fact]
    public async Task Locked_period_rejects_edits_from_the_api_and_from_direct_sql()
    {
        var period = await LockedPeriodAsync();

        await RejectedAsync(await RecordAsync(period, 3), HttpStatusCode.Conflict, "VOL_PERIOD_LOCKED");
        foreach (var sql in new[]
        {
            "UPDATE volume.volume_record SET quantity = 99 WHERE period_id = @period",
            "DELETE FROM volume.volume_record WHERE period_id = @period",
            "UPDATE volume.volume_period SET period_to = '2026-10-30' WHERE id = @period",
        })
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(sql, new { period }));
            Assert.Contains("VOL_PERIOD_LOCKED", error.MessageText);
        }
    }

    [Fact]
    public async Task Only_a_locked_period_can_be_signed()
    {
        var period = await OpenPeriodAsync();
        await OkAsync(await RecordAsync(period, 8));
        await RejectedAsync(await PostAsync(SeedUser.OPSLEAD, $"{Periods}/{period}/sign", new { }), HttpStatusCode.Conflict, "VOL_PERIOD_NOT_LOCKED");

        await OkAsync(await LockAsync(period));
        await OkAsync(await PostAsync(SeedUser.OPSLEAD, $"{Periods}/{period}/sign", new { }));
    }

    [Fact]
    public async Task Operations_staff_cannot_lock_a_period()
    {
        var period = await OpenPeriodAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await LockAsync(period, SeedUser.OPS01)).StatusCode);
    }

    [Fact]
    public async Task Overlapping_periods_are_rejected_even_when_created_at_the_same_time()
    {
        var contract = await ActiveContractAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => CreatePeriodAsync(contract)));

        Assert.Single(responses, x => x.IsSuccessStatusCode);
        foreach (var response in responses.Where(x => !x.IsSuccessStatusCode))
            await RejectedAsync(response, HttpStatusCode.Conflict, "VOL_PERIOD_OVERLAP");
        await RejectedAsync(await CreatePeriodAsync(contract, "2026-10-31", "2026-11-30"), HttpStatusCode.Conflict, "VOL_PERIOD_OVERLAP");
        await OkAsync(await CreatePeriodAsync(contract, "2026-11-01", "2026-11-30"));
    }

    [Fact]
    public async Task Billing_hold_blocks_reopening_and_a_reopened_period_needs_a_new_calculation()
    {
        var period = await LockedPeriodAsync();
        var sheet = Guid.NewGuid();
        await OkAsync(await HoldAsync(period, sheet, 1));

        await RejectedAsync(await ReopenAsync(period), HttpStatusCode.Conflict, "VOL_PERIOD_HELD_BY_BILLING");
        await OkAsync(await SendAsync(SeedUser.ACC01, HttpMethod.Delete, $"{Periods}/{period}/holds/{sheet}"));
        await RejectedAsync(await ReopenAsync(period, "ngắn"), HttpStatusCode.UnprocessableContent, "VOL_REOPEN_REASON_REQUIRED");

        var reopened = await OkAsync(await ReopenAsync(period));
        Assert.Equal("REOPENED", reopened.GetProperty("status").GetString());
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM volume.volume_period WHERE id = @period AND signature_hash IS NOT NULL", new { period }));
        Assert.Equal(2, (await OkAsync(await LockAsync(period))).GetProperty("lockSeq").GetInt32());
        await RejectedAsync(await HoldAsync(period, sheet, 1), HttpStatusCode.Conflict, "VOL_PERIOD_CHANGED_SINCE_CALC");
    }

    [Fact]
    public async Task Hold_and_reopen_at_the_same_time_never_both_succeed()
    {
        var periods = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => LockedPeriodAsync()));

        foreach (var period in periods)
        {
            var results = await Task.WhenAll(HoldAsync(period, Guid.NewGuid(), 1), ReopenAsync(period));
            Assert.Single(results, x => x.IsSuccessStatusCode);
        }
    }

    [Fact]
    public async Task Import_with_one_wrong_row_writes_nothing()
    {
        var period = await OpenPeriodAsync();

        var batch = await OkAsync(await UploadAsync(period, Header
            + $"{Service},2026-10-05,5,CONT20,A-1\n"
            + $"{Service},2026-11-05,\"2,5\",TEU,A-1\n"));

        Assert.Equal(1, batch.GetProperty("errorRows").GetInt32());
        var columns = batch.GetProperty("errors").EnumerateArray().Select(x => x.GetProperty("column").GetString()!).ToArray();
        Assert.Equal(["uom", "occurredOn", "quantity", "reference"], columns);
        await RejectedAsync(await PostAsync(SeedUser.OPS01, $"/api/v1/volume-imports/{batch.GetProperty("id").GetGuid()}/commit"),
            HttpStatusCode.Conflict, "VOL_IMPORT_NOT_VALIDATED");
        Assert.Equal(0, await RecordsAsync(period));
    }

    [Fact]
    public async Task Import_is_committed_once_and_the_same_file_is_refused()
    {
        var period = await OpenPeriodAsync();
        var csv = Header + $"{Service},2026-10-05,5,CONT20,B-1\n{Service},2026-10-06,6,CONT20,B-2\n";

        var batch = (await OkAsync(await UploadAsync(period, csv))).GetProperty("id").GetGuid();
        Assert.Equal(0, await RecordsAsync(period));
        var commits = await Task.WhenAll(Enumerable.Range(0, 3)
            .Select(_ => PostAsync(SeedUser.OPS01, $"/api/v1/volume-imports/{batch}/commit")));

        Assert.Single(commits, x => x.IsSuccessStatusCode);
        Assert.Equal(2, await RecordsAsync(period));
        await RejectedAsync(await UploadAsync(period, csv), HttpStatusCode.Conflict, "VOL_IMPORT_DUPLICATE_FILE");
        // Imported rows still have to be reconciled before the period can be locked.
        await RejectedAsync(await LockAsync(period), HttpStatusCode.Conflict, "VOL_PENDING_RECORDS");
    }
}
