using System.Net;
using System.Text.Json;
using PortFlow.Tests.Support;
using PortFlow.Tests.Support.Security;

namespace PortFlow.Tests.F11;

public sealed class SchedulerAdminIT(IntegrationFixture fixture) : IntegrationTest(fixture)
{
    [Fact]
    public async Task ListsRegisteredJobsIncludingF11ReminderForSystemAdminOnly()
    {
        var response = await Http.GetAsync("/api/v1/admin/scheduler/jobs");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var jobs = (await ReadJsonAsync(response)).EnumerateArray().ToArray();
        var reminder = Assert.Single(jobs, job =>
            job.GetProperty("name").GetString() == "f11-contract-expiry-reminder");
        Assert.Equal("ContractReminderJob", reminder.GetProperty("jobType").GetString());
        Assert.Equal("cron", reminder.GetProperty("scheduleKind").GetString());
        Assert.Equal("Asia/Ho_Chi_Minh", reminder.GetProperty("timeZone").GetString());
        Assert.Contains(jobs, job => job.GetProperty("name").GetString() == "outbox-resubmit");
        Assert.All(jobs, job => Assert.Equal(JsonValueKind.Null, job.GetProperty("error").ValueKind));

        using var sales = ClientAs(SeedUser.SALES01);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await sales.GetAsync("/api/v1/admin/scheduler/jobs")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await Anonymous.GetAsync("/api/v1/admin/scheduler/jobs")).StatusCode);
    }

    [Fact]
    public async Task RunsRegisteredJobManuallyAndRejectsUnknownName()
    {
        var request = Json(HttpMethod.Post, "/api/v1/admin/scheduler/jobs/outbox-resubmit/run", null,
            Guid.NewGuid().ToString());
        using var response = await Http.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await ReadJsonAsync(response);
        Assert.Equal("outbox-resubmit", result.GetProperty("name").GetString());
        Assert.Equal("SUCCEEDED", result.GetProperty("status").GetString());

        using var missing = await Http.SendAsync(Json(HttpMethod.Post,
            "/api/v1/admin/scheduler/jobs/not-a-job/run", null, Guid.NewGuid().ToString()));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("SYS_NOT_FOUND", await ErrorCodeAsync(missing));

        using var sales = ClientAs(SeedUser.SALES01);
        using var forbidden = await sales.SendAsync(Json(HttpMethod.Post,
            "/api/v1/admin/scheduler/jobs/outbox-resubmit/run", null, Guid.NewGuid().ToString()));
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }
}
