using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using PortFlow.Contract.Api;
using PortFlow.Shared.Domain;
using PortFlow.Tests.Support;
using PortFlow.Tests.Support.Security;

namespace PortFlow.Tests.Contract;

public sealed class ContractReminderCandidatesIT(IntegrationFixture fixture) : IntegrationTest(fixture)
{
    private async Task<Guid> Seed(LocalDate day, int daysLeft, string status = "ACTIVE", bool period = true,
        Guid? owner = null, bool signed = true)
    {
        var id = Guid.NewGuid();
        await ExecuteAsync("""
            INSERT INTO contract.contract(id,number,customer_id,title,effective_from,effective_to,value,
                payment_days,payment_method,status,requires_esign,signing_state,owner_department_id,submitter_id,created_by,updated_by,cancel_reason)
            VALUES(@id,@number,@customer,'Reminder test',@start,@end,1,30,'BANK_TRANSFER',@status,true,@signing,@department,@owner,@creator,@creator,CASE WHEN @status='CANCELLED' THEN 'Reminder test cancellation' ELSE NULL END);
            """, new { id, number = "REM-" + id, customer = Guid.NewGuid(), start = day.PlusDays(-10).ToDateTimeUnspecified(), end = day.PlusDays(daysLeft).ToDateTimeUnspecified(),
            status, signing = signed ? "SIGNED" : "PENDING", department = SeedUser.DEPT_KD, owner, creator = SeedUser.SALES01.Id });
        if (period) await ExecuteAsync("""
            INSERT INTO contract.contract_active_period(id,contract_id,valid_from,valid_to,reason,recorded_at)
            VALUES(@periodId,@id,@start,@end,'ACTIVATION',now())
            """, new { periodId = Guid.NewGuid(), id, start = day.PlusDays(-10).ToDateTimeUnspecified(), end = day.PlusDays(Math.Max(0, daysLeft)).ToDateTimeUnspecified() });
        return id;
    }
    private async Task<ContractReminderCandidatesPage> Query(LocalDate day, LocalDate from, LocalDate to, Guid? cursor = null, int limit = 100)
    {
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IContractQuery>().GetReminderCandidatesAsync(day, from, to, cursor, limit);
    }
    private Task<ContractReminderCandidatesPage> Window(LocalDate day, Guid? cursor = null, int limit = 100) => Query(day, day.PlusDays(1), day.PlusDays(30), cursor, limit);

    [Fact]
    public async Task Inclusive_range_catches_missed_thresholds_and_resolves_owner_without_publishing()
    {
        var day = new LocalDate(2071, 1, 10);
        var ids = new List<Guid>();
        foreach (var remaining in new[] { 1, 5, 7, 14, 15, 28, 30 }) ids.Add(await Seed(day, remaining, owner: SeedUser.SALESMGR.Id));
        var fallback = await Seed(day, 20);
        await Seed(day, 0); await Seed(day, -1); var initiallyTooFar = await Seed(day, 31);
        var publications = await CountAsync("SELECT count(*) FROM shared.event_publication");
        var page = await Window(day);
        Assert.Equal(8, page.Items.Count);
        Assert.Null(page.NextCursor);
        Assert.Equal(ids.OrderBy(x => x).ToArray(), page.Items.Where(x => x.ContractId != fallback).Select(x => x.ContractId).ToArray());
        Assert.All(page.Items.Where(x => x.ContractId != fallback), x => Assert.Equal(SeedUser.SALESMGR.Id, x.OwnerId));
        Assert.Equal(SeedUser.SALES01.Id, page.Items.Single(x => x.ContractId == fallback).OwnerId);
        Assert.All(page.Items, x => { Assert.Equal(SeedUser.DEPT_KD, x.OwnerDepartmentId); Assert.Equal(Period.DaysBetween(day, x.EffectiveTo), x.DaysLeft); });
        Assert.Equal(new[] { 7, 14, 15, 20, 28 }, (await Query(day, day.PlusDays(7), day.PlusDays(28))).Items.Select(x => x.DaysLeft).Order().ToArray());
        Assert.Empty((await Query(day, day.PlusDays(31), day.PlusDays(40))).Items);
        var catchUp = await Window(day.PlusDays(3));
        Assert.Equal(28, catchUp.Items.Single(x => x.ContractId == initiallyTooFar).DaysLeft);
        Assert.DoesNotContain(catchUp.Items, x => x.ContractId == ids[0]);
        Assert.Equal(publications, await CountAsync("SELECT count(*) FROM shared.event_publication"));
    }

    [Fact]
    public async Task Excludes_inactive_unsigned_unverified_gap_and_due_extension_but_not_future_extension()
    {
        var day = new LocalDate(2072, 1, 10);
        foreach (var status in new[] { "DRAFT", "APPROVED", "EXPIRED", "CANCELLED", "UNDER_REVIEW" }) await Seed(day, 15, status);
        await Seed(day, 15, period: false); await Seed(day, 15, signed: false);
        var gap = await Seed(day, 15);
        await ExecuteAsync("UPDATE contract.contract_active_period SET valid_from=@later WHERE contract_id=@gap", new { later = day.PlusDays(1).ToDateTimeUnspecified(), gap });
        var due = await Seed(day, 15); var future = await Seed(day, 15);
        foreach (var pair in new[] { (due, day), (future, day.PlusDays(1)) })
            await ExecuteAsync("""
                INSERT INTO contract.addendum(id,contract_id,number,seq,type,effective_from,changes,status,created_by,updated_by)
                VALUES(@id,@contract,@number,1,'EXTENSION',@date,'{}'::jsonb,'APPROVED',@actor,@actor)
                """, new { id = Guid.NewGuid(), contract = pair.Item1, number = "REM-PL-" + pair.Item1, date = pair.Item2.ToDateTimeUnspecified(), actor = SeedUser.SALES01.Id });
        Assert.Equal(future, Assert.Single((await Window(day)).Items).ContractId);
        // Due extension was applied by its owning lifecycle: the next scan sees the new target date.
        await ExecuteAsync("UPDATE contract.addendum SET status='APPLIED' WHERE contract_id=@due; UPDATE contract.contract SET effective_to=@end WHERE id=@due", new { due, end = day.PlusDays(25).ToDateTimeUnspecified() });
        Assert.Equal(day.PlusDays(25), (await Window(day)).Items.Single(x => x.ContractId == due).EffectiveTo);
    }

    [Fact]
    public async Task Cursor_pages_205_rows_without_duplicates_and_supports_deleted_cursor_and_exact_last_page()
    {
        var day = new LocalDate(2073, 1, 10);
        for (var i = 0; i < 205; i++) await Seed(day, 20);
        var expected = await ListAsync<Guid>("SELECT id FROM contract.contract WHERE effective_to=@end ORDER BY id", new { end = day.PlusDays(20).ToDateTimeUnspecified() });
        var first = await Window(day);
        Assert.Equal(100, first.Items.Count); Assert.Equal(first.Items[^1].ContractId, first.NextCursor);
        var second = await Window(day, first.NextCursor);
        Assert.Equal(100, second.Items.Count);
        var last = await Window(day, second.NextCursor);
        Assert.Equal(5, last.Items.Count); Assert.Null(last.NextCursor);
        Assert.Equal(expected, first.Items.Concat(second.Items).Concat(last.Items).Select(x => x.ContractId).ToList());
        var exact = await Window(day, second.Items[^6].ContractId, 10);
        Assert.Equal(10, exact.Items.Count); Assert.Null(exact.NextCursor);
        Assert.Empty((await Window(day, last.Items[^1].ContractId)).Items);
        var cursor = first.NextCursor!.Value;
        await ExecuteAsync("DELETE FROM contract.contract_active_period WHERE contract_id=@cursor; DELETE FROM contract.contract WHERE id=@cursor", new { cursor });
        Assert.Equal(second.Items.Select(x => x.ContractId), (await Window(day, cursor)).Items.Select(x => x.ContractId));
    }

    [Fact]
    public async Task Invalid_limit_and_reversed_range_fail_with_validation_error()
    {
        var day = new LocalDate(2074, 1, 10);
        foreach (var limit in new[] { 0, -1, 101, int.MaxValue })
            Assert.Equal("SYS_VALIDATION", (await Assert.ThrowsAsync<DomainException>(() => Window(day, limit: limit))).Code.Code);
        await Assert.ThrowsAsync<DomainException>(() => Query(day, day.PlusDays(2), day.PlusDays(1)));
        Assert.Empty((await Query(day, day, day)).Items);
    }
}
