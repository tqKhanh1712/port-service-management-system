using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NodaTime;
using PortFlow.Contract.Api;
using PortFlow.Notification.Events;
using PortFlow.Host.F11;
using PortFlow.Notification.Application;
using PortFlow.Pricing.Application;
using PortFlow.Shared.Config;
using PortFlow.Shared.Events;
using PortFlow.Shared.Outbox;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Scheduling;
using PortFlow.Shared.Security;
using PortFlow.Shared.Time;
using PortFlow.Tests.Support;
using PortFlow.Tests.Support.Security;

namespace PortFlow.Tests.F11;

public sealed class ContractReminderWriterIT(IntegrationFixture fixture) : IntegrationTest(fixture)
{
    private static readonly LocalDate Day = new(2081, 1, 10);
    private static readonly string EventType =
        $"{typeof(ContractExpiringSoon).FullName}, {typeof(ContractExpiringSoon).Assembly.GetName().Name}";

    [Fact]
    public async Task PersistsOneClaimAndPublicationWithSystemMetadataAndCurrentOwner()
    {
        var key = await SeedAsync();
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        var writer = Writer(scope.ServiceProvider);
        var clock = scope.ServiceProvider.GetRequiredService<IBusinessClock>();
        var startedAt = clock.Now();

        Assert.True(await writer.TryPublishAsync(key, Day));
        var publishedBy = clock.Now();
        Assert.False(await writer.TryPublishAsync(key, Day));

        var eventId = Assert.Single(await ClaimIdsAsync(key.ContractId));
        var reminder = Assert.Single(await PublicationsAsync(key.ContractId));
        Assert.Equal(eventId, reminder.Metadata.EventId);
        Assert.Equal('7', eventId.ToString("D")[14]);
        Assert.Equal(SystemUser.Instance.Id, reminder.Metadata.ActorId);
        Assert.Equal(SystemUser.Instance.FullName, reminder.Metadata.ActorName);
        Assert.InRange(reminder.Metadata.OccurredAt, startedAt, publishedBy);
        Assert.False(string.IsNullOrWhiteSpace(reminder.Metadata.CorrelationId));
        Assert.Equal(SeedUser.SALESMGR.Id, reminder.OwnerId);
        Assert.Equal(key.ContractId, reminder.ContractId);
        Assert.Equal(Number(key.ContractId), reminder.ContractNumber);
        Assert.Equal(key.EffectiveTo, reminder.EffectiveTo);
        Assert.Equal(key.ReminderThreshold, reminder.ReminderThreshold);
        Assert.Equal(typeof(ContractExpiringSoonNotificationHandler).FullName, await ScalarAsync<string>("""
            SELECT listener_id FROM shared.event_publication
            WHERE event_type=@eventType AND (serialized_event::jsonb->>'contractId')::uuid=@id
            """, new { eventType = EventType, id = key.ContractId }));
    }

    [Fact]
    public async Task ConcurrentAttemptsCommitOnlyOneClaimAndPublication()
    {
        var key = await SeedAsync();
        await using var winner = Fixture.App.Services.CreateAsyncScope();
        await using var contender = Fixture.App.Services.CreateAsyncScope();
        var firstServices = winner.ServiceProvider;
        var secondServices = contender.ServiceProvider;
        var firstConnection = await firstServices.GetRequiredService<DbSession>().OpenAsync();
        var secondConnection = await secondServices.GetRequiredService<DbSession>().OpenAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var claimed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = firstServices.GetRequiredService<ITransactionRunner>().ExecuteAsync(async ct =>
        {
            claimed.SetResult(await Writer(firstServices).TryPublishAsync(key, Day, ct));
            await release.Task.WaitAsync(ct);
        }, timeout.Token);
        try
        {
            Assert.True(await claimed.Task.WaitAsync(timeout.Token));
            var second = Writer(secondServices).TryPublishAsync(key, Day, timeout.Token);
            try
            {
                await Eventually.UntilAsync(() => ScalarAsync<bool>(
                    "SELECT @winnerPid = ANY(pg_blocking_pids(@contenderPid))",
                    new { winnerPid = firstConnection.ProcessID, contenderPid = secondConnection.ProcessID }),
                    TimeSpan.FromSeconds(5));
            }
            finally
            {
                release.TrySetResult();
                await Task.WhenAll(first, second);
            }
            Assert.False(await second);
        }
        finally
        {
            release.TrySetResult();
            await first;
        }

        Assert.Single(await ClaimIdsAsync(key.ContractId));
        Assert.Single(await PublicationsAsync(key.ContractId));
    }

    [Fact]
    public async Task CallerRollbackRemovesBothWritesAndSameDayRetrySucceeds()
    {
        var key = await SeedAsync();
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var writer = Writer(services);
        var session = services.GetRequiredService<DbSession>();
        var failure = new InvalidOperationException("Force rollback after writing outbox");
        var tx = services.GetRequiredService<ITransactionRunner>();

        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => tx.ExecuteAsync(async ct =>
        {
            Assert.True(await writer.TryPublishAsync(key, Day, ct));
            var connection = await session.OpenAsync(ct);
            var counts = await connection.QuerySingleAsync<(int Claims, int Publications)>("""
                SELECT
                    (SELECT count(*)::int FROM scheduler.contract_reminder WHERE contract_id=@id),
                    (SELECT count(*)::int FROM shared.event_publication
                     WHERE event_type=@eventType AND (serialized_event::jsonb->>'contractId')::uuid=@id)
                """, new { id = key.ContractId, eventType = EventType }, session.Transaction);
            Assert.Equal((1, 1), counts);
            throw failure;
        })));

        Assert.Empty(await ClaimIdsAsync(key.ContractId));
        Assert.Empty(await PublicationsAsync(key.ContractId));
        Assert.True(await writer.TryPublishAsync(key, Day));
        Assert.Single(await ClaimIdsAsync(key.ContractId));
        Assert.Single(await PublicationsAsync(key.ContractId));
    }

    [Fact]
    public async Task RenewalSkipsStaleScanAndAllowsNewExpiryCycle()
    {
        var oldKey = await SeedAsync();
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        var writer = Writer(scope.ServiceProvider);
        Assert.True(await writer.TryPublishAsync(oldKey, Day));

        var renewedKey = oldKey with { EffectiveTo = Day.PlusDays(30), ReminderThreshold = 30 };
        await ExecuteAsync("UPDATE contract.contract SET effective_to=@end WHERE id=@id",
            new { end = renewedKey.EffectiveTo.ToDateTimeUnspecified(), id = renewedKey.ContractId });
        Assert.False(await writer.TryPublishAsync(oldKey, Day));
        Assert.True(await writer.TryPublishAsync(renewedKey, Day));
        Assert.False(await writer.TryPublishAsync(renewedKey, Day));

        Assert.Equal(2, (await ClaimIdsAsync(oldKey.ContractId)).Distinct().Count());
        Assert.Equal(new[] { oldKey.EffectiveTo, renewedKey.EffectiveTo },
            (await PublicationsAsync(oldKey.ContractId)).Select(e => e.EffectiveTo).Order().ToArray());
    }

    [Fact]
    public async Task CancellationAndIncorrectThresholdSkipPublication()
    {
        var key = await SeedAsync();
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        var writer = Writer(scope.ServiceProvider);
        Assert.False(await writer.TryPublishAsync(key with { ReminderThreshold = 7 }, Day));

        await ExecuteAsync("UPDATE contract.contract SET status='CANCELLED', cancel_reason='Test cancellation' WHERE id=@id",
            new { id = key.ContractId });
        Assert.False(await writer.TryPublishAsync(key, Day));
        Assert.Empty(await ClaimIdsAsync(key.ContractId));
        Assert.Empty(await PublicationsAsync(key.ContractId));
    }

    [Fact]
    public async Task MissingListenerFailsWithoutPersistingClaimOrPublication()
    {
        var key = await SeedAsync();
        await using var app = Fixture.App.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            var registration = services.Single(descriptor =>
                descriptor.ImplementationInstance is DomainEventListenerRegistration listener &&
                listener.EventType == typeof(ContractExpiringSoon));
            services.Remove(registration);
        }));
        await using var scope = app.Services.CreateAsyncScope();

        await Assert.ThrowsAsync<InvalidOperationException>(() => Writer(scope.ServiceProvider).TryPublishAsync(key, Day));
        Assert.Empty(await ClaimIdsAsync(key.ContractId));
        Assert.Empty(await PublicationsAsync(key.ContractId));
    }

    [Fact]
    public async Task DailyRunScansPastFirstPageReportsPartialFailureAndRecoversOnSameDay()
    {
        var day = new LocalDate(2084, 1, 10);
        var targets = new[]
        {
            await SeedAsync(day, 30, Guid.Parse("ffffffff-ffff-ffff-ffff-000000000001")),
            await SeedAsync(day, 15, Guid.Parse("ffffffff-ffff-ffff-ffff-000000000002")),
            await SeedAsync(day, 7, Guid.Parse("ffffffff-ffff-ffff-ffff-000000000003")),
            await SeedAsync(day.PlusDays(-7), 30, Guid.Parse("ffffffff-ffff-ffff-ffff-000000000004"))
        };
        var failed = targets[1];
        await ExecuteAsync("""
            WITH inserted AS (
                INSERT INTO contract.contract(id,number,customer_id,title,effective_from,effective_to,value,
                    payment_days,payment_method,status,requires_esign,signing_state,owner_department_id,created_by,updated_by)
                SELECT ('00000000-0000-0000-0001-' || lpad(i::text, 12, '0'))::uuid,
                    'F11-PAGE-' || i, gen_random_uuid(), 'Missed reminder milestone', @start,@end,1,30,
                    'BANK_TRANSFER','ACTIVE',false,'PENDING',@department,@creator,@creator
                FROM generate_series(1,100) i
                RETURNING id
            )
            INSERT INTO contract.contract_active_period(id,contract_id,valid_from,valid_to,reason,recorded_at)
            SELECT gen_random_uuid(),id,@start,@end,'ACTIVATION',now() FROM inserted
            """, new
        {
            start = day.PlusDays(-10).ToDateTimeUnspecified(), end = day.PlusDays(29).ToDateTimeUnspecified(),
            department = SeedUser.DEPT_KD, creator = SeedUser.SALES01.Id
        });

        await using var scope = Fixture.App.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var contracts = services.GetRequiredService<IContractQuery>();
        var firstPage = await contracts.GetReminderCandidatesAsync(day, day.PlusDays(7), day.PlusDays(30));
        Assert.Equal(100, firstPage.Items.Count);
        Assert.NotNull(firstPage.NextCursor);
        Assert.All(firstPage.Items, item => Assert.Equal(29, item.DaysLeft));
        var job = new ContractReminderJob(new FixedBusinessClock(day), contracts, Writer(services));

        await ExecuteAsync($"""
            ALTER TABLE scheduler.contract_reminder
            ADD CONSTRAINT test_f11_reject_one CHECK (contract_id <> '{failed.ContractId:D}') NOT VALID
            """);
        try
        {
            var failure = await Assert.ThrowsAsync<AggregateException>(() => job.RunAsync(default));
            var candidateFailure = Assert.Single(failure.InnerExceptions);
            Assert.Contains(failed.ContractId.ToString(), candidateFailure.Message);
            Assert.Contains("SQLSTATE 23514", candidateFailure.Message);
            Assert.Null(candidateFailure.InnerException);
            Assert.Empty(await ClaimIdsAsync(failed.ContractId));
            Assert.Empty(await PublicationsAsync(failed.ContractId));
            Assert.Single(await ClaimIdsAsync(targets[0].ContractId));
            Assert.Single(await ClaimIdsAsync(targets[2].ContractId));
            var urgent = Assert.Single(await PublicationsAsync(targets[3].ContractId));
            var firstPageContract = firstPage.Items[0].ContractId;
            var lessUrgent = Assert.Single(await PublicationsAsync(firstPageContract));
            Assert.True(urgent.Metadata.OccurredAt < lessUrgent.Metadata.OccurredAt);
        }
        finally
        {
            await ExecuteAsync("ALTER TABLE scheduler.contract_reminder DROP CONSTRAINT test_f11_reject_one");
        }

        await job.RunAsync(default);
        await job.RunAsync(default);

        var targetIds = targets.Select(key => key.ContractId).ToArray();
        Assert.Equal(100, await CountAsync("""
            SELECT count(*) FROM scheduler.contract_reminder
            WHERE effective_to=@end
            """, new { end = day.PlusDays(29).ToDateTimeUnspecified() }));
        await Eventually.UntilAsync(async () => await CountAsync("""
            SELECT count(*)
            FROM scheduler.contract_reminder r
            JOIN notification.notification n ON n.source_event_id=r.event_id
            WHERE r.contract_id=ANY(@targetIds) AND n.type='contract.ExpiringSoon'
            """, new { targetIds }) == targets.Length, TimeSpan.FromSeconds(15));

        foreach (var target in targets)
        {
            var eventId = Assert.Single(await ClaimIdsAsync(target.ContractId));
            var publication = Assert.Single(await PublicationsAsync(target.ContractId));
            Assert.Equal(eventId, publication.Metadata.EventId);
            Assert.Equal(target.ReminderThreshold, publication.ReminderThreshold);
            Assert.Equal(SeedUser.SALESMGR.Id, publication.OwnerId);
            Assert.Equal(1, await CountAsync("""
                SELECT count(*) FROM notification.notification
                WHERE source_event_id=@eventId AND recipient_user_id=@owner AND link=@link
                """, new { eventId, owner = SeedUser.SALESMGR.Id, link = $"/contracts/{target.ContractId:D}" }));
        }
    }

    [Fact]
    public async Task WorkerCompositionReadsConfiguredReminderCron()
    {
        await using var worker = Fixture.App.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Portflow:Api:Enabled", "false");
            builder.UseSetting("Portflow:Jobs:Enabled", "true");
            builder.UseSetting(ContractReminderJob.CronKey, "0 30 6 * * *");
            builder.ConfigureServices(services =>
                services.PostConfigure<PortFlowOptions>(options => options.Jobs.Enabled = false));
        });

        await using var scope = worker.Services.CreateAsyncScope();
        IScheduledJob job = scope.ServiceProvider.GetRequiredService<ContractReminderJob>();
        Assert.Equal("Asia/Ho_Chi_Minh", job.Schedule.TimeZone?.Id);
        Assert.Equal(TimeSpan.FromMinutes(30),
            job.Schedule.DelayFrom(new DateTimeOffset(2085, 1, 9, 23, 0, 0, TimeSpan.Zero)));
    }

    [Fact]
    public async Task WorkerCompositionRegistersOneJobAndSharedSchedulerHonorsItsDatabaseLock()
    {
        var day = new LocalDate(2085, 1, 10);
        var key = await SeedAsync(day);
        var apiRegistrations = Fixture.App.Services.GetServices<ScheduledJobRegistration>();
        Assert.Single(apiRegistrations, r => r.JobType == typeof(ContractReminderJob));
        Assert.Single(apiRegistrations, r => r.JobType == typeof(PriceListExpiryReminderJob));

        await using var worker = Fixture.App.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Portflow:Api:Enabled", "false");
            builder.UseSetting("Portflow:Jobs:Enabled", "true");
            builder.ConfigureServices(services =>
            {
                // Exercise production registrations without starting any scheduled loops.
                services.PostConfigure<PortFlowOptions>(options => options.Jobs.Enabled = false);
                services.AddSingleton<IBusinessClock>(new FixedBusinessClock(day));
            });
        });

        var host = worker.Services;
        var registrations = host.GetServices<ScheduledJobRegistration>();
        Assert.Single(registrations, r => r.JobType == typeof(ContractReminderJob));
        Assert.Single(registrations, r => r.JobType == typeof(PriceListExpiryReminderJob));
        Assert.Single(host.GetServices<DomainEventListenerRegistration>(), r => r.EventType == typeof(ContractExpiringSoon));
        var scheduler = Assert.Single(host.GetServices<IHostedService>().OfType<JobSchedulerHostedService>());
        await using var scope = host.CreateAsyncScope();
        IScheduledJob job = scope.ServiceProvider.GetRequiredService<ContractReminderJob>();
        Assert.Equal("Asia/Ho_Chi_Minh", job.Schedule.TimeZone?.Id);
        Assert.Equal(TimeSpan.FromMinutes(1),
            job.Schedule.DelayFrom(new DateTimeOffset(2085, 1, 10, 0, 59, 0, TimeSpan.Zero)));

        var locks = host.GetRequiredService<JobLockProvider>();
        Assert.True(await locks.TryLockAsync(job.Name, job.LockAtMostFor, default));
        try
        {
            await scheduler.RunOnceAsync(typeof(ContractReminderJob), default);
            Assert.Empty(await ClaimIdsAsync(key.ContractId));
            Assert.Empty(await PublicationsAsync(key.ContractId));
        }
        finally
        {
            await locks.UnlockAsync(job.Name, job.LockAtLeastFor, default);
        }

        await scheduler.RunOnceAsync(typeof(ContractReminderJob), default);
        var eventId = Assert.Single(await ClaimIdsAsync(key.ContractId));
        Assert.Equal(eventId, Assert.Single(await PublicationsAsync(key.ContractId)).Metadata.EventId);
        await Eventually.UntilAsync(async () => await CountAsync("""
            SELECT count(*) FROM notification.notification
            WHERE source_event_id=@eventId AND recipient_user_id=@owner AND type='contract.ExpiringSoon'
            """, new { eventId, owner = SeedUser.SALESMGR.Id }) == 1, TimeSpan.FromSeconds(15));
        Assert.True(await ScalarAsync<bool>(
            "SELECT lock_until <= now() FROM shared.shedlock WHERE name=@name", new { name = job.Name }));
    }
    [Theory]
    [InlineData(1, true)]
    [InlineData(7, true)]
    [InlineData(8, false)]
    public async Task RecoveryUsesOriginalThresholdAndActualDaysLeft(int lateDays, bool expected)
    {
        var key = await SeedAsync();
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        var writer = Writer(scope.ServiceProvider);
        var today = Day.PlusDays(lateDays);
        Assert.Equal(expected, await writer.TryPublishAsync(key, today));
        Assert.False(await writer.TryPublishAsync(key, today));
        var publications = await PublicationsAsync(key.ContractId);
        if (!expected)
        {
            Assert.Empty(publications);
            Assert.Empty(await ClaimIdsAsync(key.ContractId));
            return;
        }

        var published = Assert.Single(publications);
        Assert.Equal(15, published.ReminderThreshold);
        Assert.Equal(15 - lateDays, published.DaysLeft);
        await Eventually.UntilAsync(async () => await CountAsync("""
            SELECT count(*) FROM notification.notification
            WHERE source_event_id=@eventId AND body LIKE @days
            """, new { eventId = published.Metadata.EventId, days = $"% sau {15 - lateDays} ngày%" }) == 1,
            TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task ScanDeadlineReachedDuringPublicationRollsBackMarkerAndOutbox()
    {
        var key = await SeedAsync();
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        var writer = Writer(scope.ServiceProvider);
        var checks = 0;
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() =>
            writer.TryPublishAsync(key, Day, isScanCurrent: () => ++checks == 1));
        Assert.Empty(await ClaimIdsAsync(key.ContractId));
        Assert.Empty(await PublicationsAsync(key.ContractId));
        Assert.True(await writer.TryPublishAsync(key, Day.PlusDays(1)));
    }

    [Fact]
    public async Task NewerCommittedMilestonePreventsOlderReminderForSameExpiry()
    {
        var key = await SeedAsync();
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        var writer = Writer(scope.ServiceProvider);
        var newer = key with { ReminderThreshold = 7 };
        Assert.True(await writer.TryPublishAsync(newer, Day.PlusDays(9)));
        Assert.False(await writer.TryPublishAsync(key, Day.PlusDays(1)));
        Assert.Equal(7, Assert.Single(await PublicationsAsync(key.ContractId)).ReminderThreshold);
    }

    [Fact]
    public async Task HostedWorkerRestartRecoversMissedDayWithoutDuplicateRealtimePublication()
    {
        var thresholdDay = new LocalDate(2086, 1, 10);
        var key = await SeedAsync(thresholdDay);
        var clock = new FixedBusinessClock(thresholdDay);
        await using var worker = Fixture.App.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Portflow:Api:Enabled", "false");
            builder.UseSetting("Portflow:Jobs:Enabled", "true");
            builder.ConfigureServices(services =>
            {
                services.PostConfigure<PortFlowOptions>(options => options.Jobs.Enabled = false);
                services.AddSingleton<IBusinessClock>(clock);
            });
        });

        var host = worker.Services;
        var lockProvider = host.GetRequiredService<JobLockProvider>();
        JobSchedulerHostedService NewScheduler() => new(
            [new ScheduledJobRegistration(typeof(ContractReminderJob))],
            host.GetRequiredService<IServiceScopeFactory>(), lockProvider,
            Options.Create(new PortFlowOptions { Jobs = new() { Enabled = true } }),
            NullLogger<JobSchedulerHostedService>.Instance);

        using var stopping = new CancellationTokenSource(TimeSpan.FromSeconds(65));
        using (var initial = NewScheduler())
        {
            await initial.StartAsync(stopping.Token);
            await initial.StopAsync(stopping.Token);
        }
        Assert.Empty(await ClaimIdsAsync(key.ContractId));

        clock.Date = thresholdDay.PlusDays(1);
        using var restarted = NewScheduler();
        await restarted.StartAsync(stopping.Token);
        try
        {
            await Eventually.UntilAsync(async () => (await ClaimIdsAsync(key.ContractId)).Count == 1,
                TimeSpan.FromSeconds(50));
            var published = Assert.Single(await PublicationsAsync(key.ContractId));
            Assert.Equal(14, published.DaysLeft);

            await restarted.RunOnceAsync(typeof(ContractReminderJob), stopping.Token);
            await Eventually.UntilAsync(async () => await CountAsync("""
                SELECT count(*) FROM notification.notification WHERE source_event_id=@id
                """, new { id = published.Metadata.EventId }) == 1, TimeSpan.FromSeconds(15));
            var notificationId = await ScalarAsync<Guid>(
                "SELECT id FROM notification.notification WHERE source_event_id=@id", new { id = published.Metadata.EventId });
            Assert.Single(await ClaimIdsAsync(key.ContractId));
            Assert.Single(await PublicationsAsync(key.ContractId));
            Assert.Equal(1, await CountAsync("""
                SELECT count(*) FROM shared.event_publication
                WHERE event_type LIKE '%.NotificationCreated,%' AND (serialized_event::jsonb->>'notificationId')::uuid=@notificationId
                """, new { notificationId }));
        }
        finally
        {
            await restarted.StopAsync(CancellationToken.None);
        }
    }

    private sealed class FixedBusinessClock(LocalDate day) : IBusinessClock
    {
        public DateTimeZone Zone => IBusinessClock.DefaultZone;
        public LocalDate Date { get; set; } = day;
        public Instant Now() => Date.AtStartOfDayInZone(Zone).ToInstant();
    }
    private static ContractReminderWriter Writer(IServiceProvider services) =>
        ActivatorUtilities.CreateInstance<ContractReminderWriter>(services);

    private async Task<ContractReminderKey> SeedAsync(LocalDate? businessDate = null, int threshold = 15, Guid? contractId = null)
    {
        var day = businessDate ?? Day;
        var id = contractId ?? Guid.NewGuid();
        var expiry = day.PlusDays(threshold);
        await ExecuteAsync("""
            INSERT INTO contract.contract(id,number,customer_id,title,effective_from,effective_to,value,
                payment_days,payment_method,status,requires_esign,signing_state,owner_department_id,submitter_id,created_by,updated_by)
            VALUES(@id,@number,@customer,'Reminder writer test',@start,@end,1,30,'BANK_TRANSFER',
                'ACTIVE',true,'SIGNED',@department,@owner,@creator,@creator);
            INSERT INTO contract.contract_active_period(id,contract_id,valid_from,valid_to,reason,recorded_at)
            VALUES(gen_random_uuid(),@id,@start,@end,'ACTIVATION',now());
            """, new
        {
            id, number = Number(id), customer = Guid.NewGuid(), start = day.PlusDays(-10).ToDateTimeUnspecified(),
            end = expiry.ToDateTimeUnspecified(), department = SeedUser.DEPT_KD,
            owner = SeedUser.SALESMGR.Id, creator = SeedUser.SALES01.Id
        });
        return new ContractReminderKey(id, expiry, threshold);
    }

    private Task<List<Guid>> ClaimIdsAsync(Guid id) =>
        ListAsync<Guid>("SELECT event_id FROM scheduler.contract_reminder WHERE contract_id=@id", new { id });

    private async Task<ContractExpiringSoon[]> PublicationsAsync(Guid id) =>
        (await ListAsync<string>("""
            SELECT serialized_event FROM shared.event_publication
            WHERE event_type=@eventType AND (serialized_event::jsonb->>'contractId')::uuid=@id
            """, new { id, eventType = EventType }))
        .Select(payload => JsonSerializer.Deserialize<ContractExpiringSoon>(payload, JsonConfig.Options)!).ToArray();

    [Fact]
    public async Task StaleLockOwnerCannotUnlockNewerAcquisitionOnSameHost()
    {
        var lockName = "job-lock-" + Guid.NewGuid().ToString("N")[..12];
        var locks = Fixture.App.Services.GetRequiredService<JobLockProvider>();

        var owner1 = await locks.TryAcquireAsync(lockName, TimeSpan.FromMinutes(5), default);
        Assert.NotNull(owner1);
        Assert.Null(await locks.TryAcquireAsync(lockName, TimeSpan.FromMinutes(5), default));

        // Simulate run 1 exceeding lockAtMostFor so run 2 on the same host acquires a new lock.
        await ExecuteAsync("UPDATE shared.shedlock SET lock_until = now() - interval '1 second' WHERE name=@lockName",
            new { lockName });
        var owner2 = await locks.TryAcquireAsync(lockName, TimeSpan.FromMinutes(5), default);
        Assert.NotNull(owner2);
        Assert.NotEqual(owner1, owner2);

        // Stale run 1 finishing must NOT unlock run 2's active lock.
        await locks.UnlockAsync(lockName, TimeSpan.Zero, owner1!, default);
        Assert.Null(await locks.TryAcquireAsync(lockName, TimeSpan.FromMinutes(5), default));
        Assert.True(await ScalarAsync<bool>(
            "SELECT lock_until > now() AND locked_by = @owner2 FROM shared.shedlock WHERE name=@lockName",
            new { lockName, owner2 }));

        // Run 2 unlocking with its own token releases the lock properly.
        await locks.UnlockAsync(lockName, TimeSpan.Zero, owner2!, default);
        Assert.True(await ScalarAsync<bool>(
            "SELECT lock_until <= now() FROM shared.shedlock WHERE name=@lockName", new { lockName }));
    }

    private static string Number(Guid id) => $"F11-{id:N}";
}

