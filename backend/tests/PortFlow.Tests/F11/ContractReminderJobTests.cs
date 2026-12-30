using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using NodaTime;
using NSubstitute;
using PortFlow.Contract.Api;
using PortFlow.Host.F11;
using PortFlow.Shared.Time;

namespace PortFlow.Tests.F11;

public class ContractReminderJobTests
{
    private static readonly LocalDate BusinessDate = new(2026, 11, 18);
    private readonly IContractQuery _contracts = Substitute.For<IContractQuery>();
    private readonly TestClock _clock = new();
    private readonly IContractReminderWriter _writer = Substitute.For<IContractReminderWriter>();

    [Fact]
    public void ScheduleUsesVietnamTimeForUtcWorker()
    {
        var job = new ContractReminderJob(_clock, _contracts, _writer);
        Assert.Equal(TimeSpan.FromSeconds(30), job.InitialDelay);
        var schedule = job.Schedule;
        Assert.Equal("Asia/Ho_Chi_Minh", schedule.TimeZone?.Id);
        var before = new DateTimeOffset(2026, 11, 18, 0, 59, 0, TimeSpan.Zero);
        var after = before.AddMinutes(2);

        Assert.Equal(TimeSpan.FromMinutes(1), schedule.DelayFrom(before));
        Assert.Equal(TimeSpan.FromHours(24) - TimeSpan.FromMinutes(1), schedule.DelayFrom(after));
    }

    [Fact]
    public void ConfiguredCronRunsInVietnamTime()
    {
        var job = new ContractReminderJob(_clock, _contracts, _writer, config: Config("0 30 6 * * *"));

        // 06:30 in Vietnam is 23:30 UTC on the previous day.
        var before = new DateTimeOffset(2026, 11, 17, 23, 0, 0, TimeSpan.Zero);
        Assert.Equal(TimeSpan.FromMinutes(30), job.Schedule.DelayFrom(before));
        Assert.Equal("Asia/Ho_Chi_Minh", job.Schedule.TimeZone?.Id);
    }

    [Fact]
    public void MissingCronKeepsDefaultEightAm()
    {
        var job = new ContractReminderJob(_clock, _contracts, _writer, config: Config(null));

        Assert.Equal(TimeSpan.FromMinutes(1), job.Schedule.DelayFrom(new DateTimeOffset(2026, 11, 18, 0, 59, 0, TimeSpan.Zero)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("0 8 * * *")]
    [InlineData("not a cron")]
    public void InvalidCronFailsWithConfigKey(string cron)
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            new ContractReminderJob(_clock, _contracts, _writer, config: Config(cron)));

        Assert.Contains(ContractReminderJob.CronKey, error.Message);
    }

    private static IConfiguration Config(string? cron) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { [ContractReminderJob.CronKey] = cron })
        .Build();

    [Fact]
    public async Task ScanUsesOneBusinessDateAndFindsDistinctExactMilestonesAcrossPages()
    {
        var first = Enumerable.Range(0, 100).Select(_ => Candidate(22)).ToArray();
        first[0] = Candidate(30);
        var cursor = first[^1].ContractId;
        var at15 = Candidate(15);
        var at7 = Candidate(7);
        using var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;

        Query(null, token).Returns(_ =>
        {
            return Task.FromResult(new ContractReminderCandidatesPage(first, cursor));
        });
        Query(cursor, token).Returns(Task.FromResult(new ContractReminderCandidatesPage(
            [at15, at7, first[0], Candidate(22), Candidate(31)], null)));

        await new ContractReminderJob(_clock, _contracts, _writer).RunAsync(token);

        await _writer.Received(1).TryPublishAsync(new(first[0].ContractId, first[0].EffectiveTo, 30), BusinessDate, token, Arg.Any<Func<bool>>());
        await _writer.Received(1).TryPublishAsync(new(at15.ContractId, at15.EffectiveTo, 15), BusinessDate, token, Arg.Any<Func<bool>>());
        await _writer.Received(1).TryPublishAsync(new(at7.ContractId, at7.EffectiveTo, 7), BusinessDate, token, Arg.Any<Func<bool>>());
        Assert.Equal(3, _writer.ReceivedCalls().Count());
        Received.InOrder(() =>
        {
            _ = Query(null, token);
            _ = Query(cursor, token);
        });
        Assert.Equal(2, _contracts.ReceivedCalls().Count());
    }

    [Fact]
    public async Task ScanFollowsCursorOnEmptyPageAndStopsAtEmptyFinalPage()
    {
        var cursor = Guid.NewGuid();
        Query(null).Returns(Task.FromResult(new ContractReminderCandidatesPage([], cursor)));
        Query(cursor).Returns(Task.FromResult(new ContractReminderCandidatesPage([], null)));

        await new ContractReminderJob(_clock, _contracts, _writer).RunAsync(default);
        Assert.Empty(_writer.ReceivedCalls());
        Received.InOrder(() =>
        {
            _ = Query(null);
            _ = Query(cursor);
        });
        Assert.Equal(2, _contracts.ReceivedCalls().Count());
    }

    [Fact]
    public async Task RunAsyncDoesNotQueryIfAlreadyCancelled()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new ContractReminderJob(_clock, _contracts, _writer).RunAsync(cancellation.Token));

        Assert.Empty(_contracts.ReceivedCalls());
    }

    [Fact]
    public async Task RunAsyncStopsPagingWhenCancelledDuringQuery()
    {
        using var cancellation = new CancellationTokenSource();
        Query(null, cancellation.Token).Returns(_ =>
        {
            cancellation.Cancel();
            return Task.FromResult(new ContractReminderCandidatesPage([], Guid.NewGuid()));
        });

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new ContractReminderJob(_clock, _contracts, _writer).RunAsync(cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Single(_contracts.ReceivedCalls());
    }

    [Fact]
    public async Task RunAsyncPropagatesQueryFailureOnLaterPage()
    {
        var cursor = Guid.NewGuid();
        var failure = new InvalidOperationException("F04 query failed");
        Query(null).Returns(Task.FromResult(new ContractReminderCandidatesPage([Candidate(30)], cursor)));
        Query(cursor).Returns(Task.FromException<ContractReminderCandidatesPage>(failure));

        var logger = Substitute.For<ILogger<ContractReminderJob>>();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new ContractReminderJob(_clock, _contracts, _writer, logger).RunAsync(default));

        Assert.Same(failure, error);
        var logs = logger.ReceivedCalls().Where(call => call.GetMethodInfo().Name == nameof(ILogger.Log))
            .Select(call => ((IEnumerable<KeyValuePair<string, object?>>)call.GetArguments()[2]!).ToDictionary()).ToArray();
        var start = Assert.Single(logs, log => log.ContainsKey("BusinessDate") && !log.ContainsKey("Outcome"));
        var end = Assert.Single(logs, log => log.ContainsKey("Outcome"));
        Assert.Equal(start["ReminderRunId"], end["ReminderRunId"]);
        Assert.Equal("scan_failed", end["Outcome"]);
        Assert.Equal(1, end["Examined"]);
        Assert.Equal(1, end["UnprocessedObserved"]);
        Assert.Equal(0, end["Committed"]);
        Assert.Equal(false, end["DiscoveryComplete"]);
        Assert.Empty(_writer.ReceivedCalls());
        Assert.Equal(2, _contracts.ReceivedCalls().Count());
    }

    [Fact]
    public async Task ScanStopsAtBusinessMidnightAndRestartRescansFromBeginning()
    {
        var candidate = Candidate(30);
        Query(null).Returns(_ =>
        {
            _clock.NowValue = Instant.FromUtc(2026, 11, 18, 17, 1);
            return Task.FromResult(new ContractReminderCandidatesPage([candidate], null));
        });
        await new ContractReminderJob(_clock, _contracts, _writer).RunAsync(default);
        Assert.Empty(_writer.ReceivedCalls());

        var tomorrow = BusinessDate.PlusDays(1);
        _contracts.GetReminderCandidatesAsync(tomorrow, tomorrow.PlusDays(1), tomorrow.PlusDays(30), null, 100, default)
            .Returns(new ContractReminderCandidatesPage([candidate], null));
        await new ContractReminderJob(_clock, _contracts, _writer).RunAsync(default);
        await _writer.Received(1).TryPublishAsync(new(candidate.ContractId, candidate.EffectiveTo, 30),
            tomorrow, default, Arg.Any<Func<bool>>());
    }

    [Fact]
    public async Task RecoveryAttemptsOldestEligibleMilestoneFirst()
    {
        var exact = Candidate(7);
        var late = Candidate(14);
        var lastDay = Candidate(23);
        Query(null).Returns(new ContractReminderCandidatesPage([exact, late, lastDay], null));
        await new ContractReminderJob(_clock, _contracts, _writer).RunAsync(default);

        Received.InOrder(() =>
        {
            _ = _writer.TryPublishAsync(new(lastDay.ContractId, lastDay.EffectiveTo, 30), BusinessDate, default, Arg.Any<Func<bool>>());
            _ = _writer.TryPublishAsync(new(late.ContractId, late.EffectiveTo, 15), BusinessDate, default, Arg.Any<Func<bool>>());
            _ = _writer.TryPublishAsync(new(exact.ContractId, exact.EffectiveTo, 7), BusinessDate, default, Arg.Any<Func<bool>>());
        });
    }

    private Task<ContractReminderCandidatesPage> Query(Guid? cursor, CancellationToken token = default) =>
        _contracts.GetReminderCandidatesAsync(BusinessDate, BusinessDate.PlusDays(1), BusinessDate.PlusDays(30),
            cursor, 100, token);

    private static ContractReminderCandidate Candidate(int daysUntilExpiry) =>
        new(Guid.NewGuid(), "CTR", Guid.NewGuid(), BusinessDate.PlusDays(daysUntilExpiry), daysUntilExpiry,
            Guid.NewGuid(), Guid.NewGuid());

    private sealed class TestClock : IBusinessClock
    {
        public DateTimeZone Zone => IBusinessClock.DefaultZone;
        public Instant NowValue { get; set; } = Instant.FromUtc(2026, 11, 18, 16, 59);
        public Instant Now() => NowValue;
    }
}
