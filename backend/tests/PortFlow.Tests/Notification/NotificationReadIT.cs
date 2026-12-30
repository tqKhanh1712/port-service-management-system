using System.Net;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using PortFlow.Notification.Infrastructure;
using PortFlow.Shared.Events;
using PortFlow.Shared.Persistence;
using PortFlow.Tests.Support;
using PortFlow.Tests.Support.Security;
using NotificationEntity = PortFlow.Notification.Domain.Notification;

namespace PortFlow.Tests.Notification;

public sealed class NotificationReadIT(IntegrationFixture fixture) : IntegrationTest(fixture)
{
    private static readonly Instant Now = Instant.FromUtc(2026, 11, 17, 0, 0);
    private async Task<(HttpClient Client, Guid User, Guid[] Ids)> Seed(int count = 3)
    {
        var user = Guid.NewGuid();
        var client = ClientWith(TestJwtIssuer.BearerFor(user, "read-" + user.ToString("N"), "KD", "SALES"));
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<NotificationStore>();
        var ids = new List<Guid>();
        for (int i = 0; i < count; i++)
        {
            var n = New(user); await store.InsertAsync(n); ids.Add(n.Id);
        }
        return (client, user, ids.ToArray());
    }
    private static NotificationEntity New(Guid user) => NotificationEntity.Create(user,
        new EventMetadata(Guid.NewGuid(), Now, user, "test", "test"), "test", "title", "body", null, Now);
    private static async Task<long> Count(HttpClient client) =>
        (await ReadJsonAsync(await client.GetAsync("/api/v1/notifications/unread-count"))).GetProperty("count").GetInt64();

    [Fact]
    public async Task CountIsGlobalAndRecipientScoped()
    {
        var (a, _, _) = await Seed(23); var (b, _, _) = await Seed(2);
        Assert.Equal(23, await Count(a)); Assert.Equal(2, await Count(b));
        var page = await ReadJsonAsync(await a.GetAsync("/api/v1/notifications?size=1"));
        Assert.Single(page.GetProperty("items").EnumerateArray());
        Assert.Equal(23, await Count(a));
    }

    [Fact]
    public async Task MarkReadPreservesFirstTimestampAndHidesForeignIds()
    {
        var (a, user, ids) = await Seed(); var (b, _, _) = await Seed();
        Assert.Equal(HttpStatusCode.NoContent, (await a.PutAsync($"/api/v1/notifications/{ids[0]}/read", null)).StatusCode);
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<NotificationStore>();
        var first = (await store.FindAsync(user, ids[0]))!.ReadAt; Assert.NotNull(first);
        Assert.Equal(HttpStatusCode.NoContent, (await a.PutAsync($"/api/v1/notifications/{ids[0]}/read", null)).StatusCode);
        Assert.Equal(first, (await store.FindAsync(user, ids[0]))!.ReadAt);
        Assert.Equal(2, await Count(a));
        foreach (var id in new[] { ids[1], Guid.NewGuid() })
        {
            var response = await b.PutAsync($"/api/v1/notifications/{id}/read", null);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("SYS_NOT_FOUND", await ErrorCodeAsync(response));
        }
        Assert.Null((await store.FindAsync(user, ids[1]))!.ReadAt);
    }

    [Fact]
    public async Task ReadAllIsRepeatablePreservesReadRowsAndCannotTargetAnotherUser()
    {
        var (a, user, ids) = await Seed(); var (b, other, _) = await Seed();
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<NotificationStore>();
        await store.MarkReadAsync(user, ids[0], Now);
        for (int i = 0; i < 2; i++)
            Assert.Equal(HttpStatusCode.NoContent, (await a.PutAsync($"/api/v1/notifications/read-all?recipient_user_id={other}", null)).StatusCode);
        Assert.Equal(0, await Count(a)); Assert.Equal(3, await Count(b));
        Assert.Equal(Now, (await store.FindAsync(user, ids[0]))!.ReadAt);
        var later = New(user); await store.InsertAsync(later);
        Assert.Equal(1, await Count(a));
        Assert.Equal(HttpStatusCode.NoContent, (await a.PutAsync("/api/v1/notifications/read-all", null)).StatusCode);
        Assert.Equal(0, await Count(a));
    }

    [Fact]
    public async Task UncommittedConcurrentInsertRemainsUnreadUntilNextReadAll()
    {
        var (client, user, _) = await Seed();
        await using var insertScope = Fixture.App.Services.CreateAsyncScope();
        var tx = insertScope.ServiceProvider.GetRequiredService<ITransactionRunner>();
        var store = insertScope.ServiceProvider.GetRequiredService<NotificationStore>();
        var n = New(user);
        await tx.ExecuteAsync(async ct =>
        {
            await store.InsertAsync(n, ct);
            Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync("/api/v1/notifications/read-all", null)).StatusCode);
        });
        Assert.Equal(1, await Count(client));
        Assert.Null((await store.FindAsync(user, n.Id))!.ReadAt);
        await client.PutAsync("/api/v1/notifications/read-all", null);
        Assert.Equal(0, await Count(client));
    }

    [Fact]
    public async Task AllRoutesRequireAuthentication()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await Anonymous.GetAsync("/api/v1/notifications/unread-count")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Anonymous.PutAsync($"/api/v1/notifications/{Guid.NewGuid()}/read", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Anonymous.PutAsync("/api/v1/notifications/read-all", null)).StatusCode);
    }
}
