using System.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PortFlow.Shared.Config;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Idempotency;
using PortFlow.Shared.Scheduling;
using PortFlow.Shared.Security;
using PortFlow.Shared.Web;

namespace PortFlow.Host.F11;

public sealed record ScheduledJobInfo(
    string Name,
    string JobType,
    string ScheduleKind,
    string? Cron,
    string? TimeZone,
    string? FixedDelay,
    bool AutomaticEnabled,
    string? Error);

public sealed record ScheduledJobRunResult(
    string Name,
    string Status,
    long DurationMs,
    string? Error);

/// <summary>Liệt kê và chạy thủ công các job đã đăng ký, dùng cho màn hình quản trị.</summary>
public sealed class ScheduledJobAdministration(
    IEnumerable<ScheduledJobRegistration> registrations,
    IServiceScopeFactory scopes,
    JobLockProvider locks,
    IOptions<PortFlowOptions> options,
    ILogger<ScheduledJobAdministration> log)
{
    public async Task<IReadOnlyList<ScheduledJobInfo>> ListAsync(CancellationToken ct = default)
    {
        var result = new List<ScheduledJobInfo>();
        foreach (var registration in registrations)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var job = (IScheduledJob)scope.ServiceProvider.GetRequiredService(registration.JobType);
                var schedule = job.Schedule;
                result.Add(new ScheduledJobInfo(
                    job.Name,
                    registration.JobType.Name,
                    schedule.Cron is not null ? "cron" : "fixed-delay",
                    schedule.Cron?.ToString(),
                    schedule.Cron is not null ? schedule.TimeZone?.Id ?? TimeZoneInfo.Local.Id : null,
                    schedule.FixedDelay?.ToString(),
                    options.Value.Jobs.Enabled,
                    null));
            }
            catch (Exception ex)
            {
                result.Add(new ScheduledJobInfo(
                    registration.JobType.FullName ?? registration.JobType.Name,
                    registration.JobType.Name,
                    "unavailable",
                    null,
                    null,
                    null,
                    options.Value.Jobs.Enabled,
                    ex.Message));
            }
        }
        return result.OrderBy(job => job.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<ScheduledJobRunResult> RunAsync(string name, CancellationToken ct)
    {
        var registration = await FindRegistrationAsync(name, ct)
            ?? throw new DomainException(SysErrorCode.SYS_NOT_FOUND, $"Scheduled job '{name}' not found");

        await using var scope = scopes.CreateAsyncScope();
        var job = (IScheduledJob)scope.ServiceProvider.GetRequiredService(registration.JobType);
        if (!string.Equals(job.Name, name, StringComparison.Ordinal))
            throw new DomainException(SysErrorCode.SYS_NOT_FOUND, $"Scheduled job '{name}' not found");

        var elapsed = Stopwatch.StartNew();
        var lockOwner = await locks.TryAcquireAsync(job.Name, job.LockAtMostFor, ct);
        if (lockOwner is null)
        {
            return new ScheduledJobRunResult(job.Name, "LOCKED", elapsed.ElapsedMilliseconds,
                "Job đang được một tiến trình khác chạy.");
        }
        try
        {
            await job.RunAsync(ct);
            return new ScheduledJobRunResult(job.Name, "SUCCEEDED", elapsed.ElapsedMilliseconds, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Manual scheduled job {Job} failed", job.Name);
            return new ScheduledJobRunResult(job.Name, "FAILED", elapsed.ElapsedMilliseconds,
                $"{ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            await locks.UnlockAsync(job.Name, job.LockAtLeastFor, lockOwner, CancellationToken.None);
        }
    }

    private async Task<ScheduledJobRegistration?> FindRegistrationAsync(string name, CancellationToken ct)
    {
        foreach (var registration in registrations)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var job = (IScheduledJob)scope.ServiceProvider.GetRequiredService(registration.JobType);
                if (string.Equals(job.Name, name, StringComparison.Ordinal))
                    return registration;
            }
            catch
            {
                if (string.Equals(registration.JobType.Name, name, StringComparison.Ordinal))
                    return registration;
            }
        }
        return null;
    }
}

[ApiController]
[Route("api/v1/admin/scheduler/jobs")]
public sealed class SchedulerAdminController(ScheduledJobAdministration scheduler) : ControllerBase
{
    private const string SystemAdmin = "System.Admin";

    [HttpGet]
    [RequirePermission(SystemAdmin)]
    public Task<IReadOnlyList<ScheduledJobInfo>> List() => scheduler.ListAsync(HttpContext.RequestAborted);

    [HttpPost("{name}/run")]
    [Idempotent]
    [RequirePermission(SystemAdmin)]
    public async Task<ActionResult<ScheduledJobRunResult>> Run(string name) =>
        Ok(await scheduler.RunAsync(name, HttpContext.RequestAborted));
}
