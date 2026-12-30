using System.Diagnostics;
using Cronos;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using NodaTime;
using Npgsql;
using PortFlow.Contract.Api;
using PortFlow.Shared.Scheduling;
using PortFlow.Shared.Time;

namespace PortFlow.Host.F11;

/// <summary>Publishes reminders for eligible F04 contracts on the current business date.</summary>
public sealed class ContractReminderJob(IBusinessClock clock, IContractQuery contracts, IContractReminderWriter writer,
    ILogger<ContractReminderJob>? logger = null, IConfiguration? config = null) : IScheduledJob
{
    public const string DailyCron = "0 0 8 * * *";
    public const string CronKey = "Portflow:Scheduler:ContractReminderCron";
    private const int PageSize = 100;

    private static readonly TimeSpan ScanBudget = TimeSpan.FromMinutes(8);

    public TimeSpan? InitialDelay => TimeSpan.FromSeconds(30);

    public string Name => "f11-contract-expiry-reminder";

    // Parsed eagerly so an invalid value fails the worker at startup instead of after the first run.
    public JobSchedule Schedule { get; } = ParseSchedule(config?[CronKey] ?? DailyCron);

    private static JobSchedule ParseSchedule(string cron)
    {
        try
        {
            return JobSchedule.ByCron(cron, TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh"));
        }
        catch (CronFormatException ex)
        {
            throw new InvalidOperationException($"{CronKey} must be a six-field cron expression with seconds.", ex);
        }
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var runId = Guid.NewGuid();
        var businessDate = clock.Today();
        var elapsed = Stopwatch.StartNew();
        string? StopReason() => clock.Today() != businessDate ? "business_date_changed"
            : elapsed.Elapsed >= ScanBudget ? "time_budget_exhausted" : null;
        bool IsScanCurrent() => StopReason() is null;

        using var scope = logger?.BeginScope(new Dictionary<string, object>
        {
            ["ReminderRunId"] = runId,
            ["BusinessDate"] = businessDate.ToString("yyyy-MM-dd", null)
        });
        logger?.LogInformation("Contract reminder run {ReminderRunId} started for {BusinessDate}", runId, businessDate);

        var discovery = new Discovery();
        var failures = new List<Exception>();
        var committed = 0;
        var skipped = 0;
        var recovered = 0;
        var outcome = "completed";
        try
        {
            await ScanAsync(businessDate, IsScanCurrent, discovery, cancellationToken);
            if (discovery.Complete)
            {
                var ordered = discovery.Pending.Values.OrderByDescending(key => Lateness(key, businessDate))
                    .ThenBy(key => key.ContractId).ToArray();
                foreach (var batch in ordered.Chunk(PageSize))
                {
                    foreach (var reminder in batch)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (!IsScanCurrent())
                            break;

                        try
                        {
                            if (await writer.TryPublishAsync(reminder, businessDate, cancellationToken, IsScanCurrent))
                            {
                                committed++;
                                if (Lateness(reminder, businessDate) > 0)
                                    recovered++;
                            }
                            else
                                skipped++;
                        }
                        catch (ReminderScanEndedException)
                        {
                            break;
                        }
                        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                        {
                            var errorType = ex.GetType().Name;
                            var sqlState = (ex as PostgresException)?.SqlState;
                            logger?.LogWarning(
                                "Contract reminder run {ReminderRunId} candidate {ContractId} threshold {Threshold} failed with {ErrorType} SQLSTATE {SqlState}",
                                runId, reminder.ContractId, reminder.ReminderThreshold, errorType, sqlState);
                            // Shared logs the aggregate. Keep provider messages and row contents out of both logs.
                            failures.Add(new InvalidOperationException(
                                $"Contract reminder {reminder.ContractId:D}, threshold {reminder.ReminderThreshold}: {errorType}, SQLSTATE {sqlState ?? "n/a"}."));
                        }

                        discovery.Pending.Remove(reminder.ContractId);
                    }
                    if (!IsScanCurrent())
                        break;
                }
            }

            outcome = StopReason() ?? "completed";
            if (failures.Count != 0)
            {
                if (outcome == "completed")
                    outcome = "candidate_failures";
                throw new AggregateException("One or more contract reminders failed.", failures);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            outcome = "cancelled";
            throw;
        }
        catch (Exception ex) when (outcome == "completed")
        {
            outcome = "scan_failed";
            logger?.LogWarning("Contract reminder run {ReminderRunId} failed during scan with {ErrorType}",
                runId, ex.GetType().Name);
            throw;
        }
        finally
        {
            var expiredOnRollover = clock.Today() != businessDate
                ? discovery.Pending.Values.Count(key => Lateness(key, businessDate) >= ContractReminderPolicy.RecoveryWindowDays ||
                    key.EffectiveTo <= businessDate.PlusDays(1))
                : 0;
            logger?.LogInformation(
                "Contract reminder run {ReminderRunId} ended for {BusinessDate} with {Outcome} in {DurationMs}ms: examined {Examined}, committed {Committed}, skipped {Skipped}, failed {Failed}, recovered {Recovered}, outside window {OutsideWindow}, expired on rollover {ExpiredOnRollover}, unprocessed observed {UnprocessedObserved}, discovery complete {DiscoveryComplete}",
                runId, businessDate, outcome, elapsed.ElapsedMilliseconds, discovery.Examined, committed, skipped,
                failures.Count, recovered, discovery.OutsideWindow, expiredOnRollover, discovery.Pending.Count, discovery.Complete);
        }
    }

    private static int Lateness(ContractReminderKey key, LocalDate businessDate) =>
        Period.Between(key.EffectiveTo.PlusDays(-key.ReminderThreshold), businessDate, PeriodUnits.Days).Days;

    private async Task ScanAsync(LocalDate businessDate, Func<bool> isScanCurrent, Discovery discovery,
        CancellationToken cancellationToken)
    {
        var earliestExpiry = businessDate.PlusDays(1);
        var latestExpiry = businessDate.PlusDays(ContractReminderPolicy.Thresholds.Max());
        Guid? cursor = null;

        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!isScanCurrent())
                return;
            var page = await contracts.GetReminderCandidatesAsync(
                businessDate, earliestExpiry, latestExpiry, cursor, PageSize, cancellationToken);

            foreach (var candidate in page.Items)
            {
                discovery.Examined++;
                if (ContractReminderPolicy.SelectReminder(candidate.ContractId, candidate.EffectiveTo, businessDate) is { } reminder)
                    discovery.Pending[reminder.ContractId] = reminder;
                else
                    discovery.OutsideWindow++;
            }

            cancellationToken.ThrowIfCancellationRequested();
            cursor = page.NextCursor;
        } while (cursor is not null);

        discovery.Complete = true;
    }

    private sealed class Discovery
    {
        public Dictionary<Guid, ContractReminderKey> Pending { get; } = [];
        public int Examined { get; set; }
        public int OutsideWindow { get; set; }
        public bool Complete { get; set; }
    }
}
