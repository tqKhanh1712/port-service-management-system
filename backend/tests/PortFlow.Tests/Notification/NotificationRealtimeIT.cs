using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PortFlow.Notification.Events;
using PortFlow.Notification.Realtime;
using PortFlow.Shared.Events;
using PortFlow.Shared.Messaging;
using PortFlow.Shared.Outbox;
using PortFlow.Shared.Persistence;
using PortFlow.Tests.Support;
using PortFlow.Tests.Support.Security;
using PortFlow.Workflow.Api;
using PortFlow.Workflow.Api.Events;
using NodaTime;

namespace PortFlow.Tests.Notification;

public sealed class NotificationRealtimeIT(IntegrationFixture fixture) : IntegrationTest(fixture)
{
    private static EventMetadata Metadata() => new(Guid.NewGuid(), SystemClock.Instance.GetCurrentInstant(), Guid.NewGuid(), "test", "test");
    private async Task<WebSocket> Connect(SeedUser user)
    {
        var client = Fixture.App.Server.CreateWebSocketClient();
        client.ConfigureRequest = request => request.Headers["Authorization"] = TestJwtIssuer.Bearer(user);
        var socket = await client.ConnectAsync(new Uri("ws://localhost"+NotificationHub.Path), default);
        await socket.SendAsync(Encoding.UTF8.GetBytes("{\"protocol\":\"json\",\"version\":1}\u001e"), WebSocketMessageType.Text, true, default);
        var buffer = new byte[4096];
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await socket.ReceiveAsync(buffer, timeout.Token);
        return socket;
    }
    private async Task<string> Receive(WebSocket socket)
    {
        var buffer = new byte[8192];
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var received = await socket.ReceiveAsync(buffer, timeout.Token);
        return Encoding.UTF8.GetString(buffer, 0, received.Count);
    }

    [Fact]
    public async Task CommittedWorkflowNotificationsTraverseRabbitAndReachOnlyTheirUsers()
    {
        using var a = await Connect(SeedUser.SALESMGR);
        using var b = await Connect(SeedUser.LEGAL01);
        var source = Metadata();
        var e = new StepAssigned(source, Guid.NewGuid(), "DEMO", Guid.NewGuid(), 1, 1, "review",
            new[] { SeedUser.SALESMGR.Id, SeedUser.LEGAL01.Id }, null, SeedUser.SALES01.Id, DocumentSummary.Empty());
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        var tx = scope.ServiceProvider.GetRequiredService<ITransactionRunner>();
        var handler = scope.ServiceProvider.GetRequiredService<PortFlow.Notification.Application.StepAssignedNotificationHandler>();
        await tx.ExecuteAsync(ct => handler.HandleAsync(e, ct));
        foreach (var pair in new[] { (a, SeedUser.SALESMGR.Id), (b, SeedUser.LEGAL01.Id) })
        {
            var frame = await Receive(pair.Item1);
            var invocation = frame.Split('\u001e', StringSplitOptions.RemoveEmptyEntries).Select(text => JsonDocument.Parse(text))
                .First(j => j.RootElement.TryGetProperty("target", out var t) && t.GetString()=="NotificationCreated");
            var payload = invocation.RootElement.GetProperty("arguments")[0];
            Assert.Single(payload.EnumerateObject());
            var id = payload.GetProperty("notificationId").GetGuid();
            Assert.Equal(1, await CountAsync("SELECT count(*) FROM notification.notification WHERE id=@id AND recipient_user_id=@recipient AND source_event_id=@source", new { id, recipient=pair.Item2, source=source.EventId }));
        }
        await tx.ExecuteAsync(ct => handler.HandleAsync(e, ct));
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM shared.event_publication p JOIN notification.notification n ON n.id=(p.serialized_event::jsonb->>'notificationId')::uuid WHERE p.event_type LIKE '%NotificationCreated,%' AND n.source_event_id=@source", new { source=source.EventId }));
    }

    [Fact]
    public async Task WorkerServiceContainerPublishesThroughRabbitToApiHub()
    {
        using var socket = await Connect(SeedUser.SALESMGR);
        var apiOptions = Fixture.App.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<PortFlow.Shared.Config.PortFlowOptions>>().Value;
        var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateBuilder();
        Microsoft.Extensions.Configuration.MemoryConfigurationBuilderExtensions.AddInMemoryCollection(builder.Configuration,
            new Dictionary<string, string?> {
                ["Portflow:Datasource:Url"] = Fixture.Postgres.GetConnectionString(),
                ["Portflow:Rabbit:Host"] = apiOptions.Rabbit.Host,
                ["Portflow:Rabbit:Port"] = apiOptions.Rabbit.Port.ToString(),
                ["Portflow:Rabbit:Username"] = apiOptions.Rabbit.Username,
                ["Portflow:Rabbit:Password"] = apiOptions.Rabbit.Password });
        PortFlow.Shared.SharedModule.AddPortFlowShared(builder);
        PortFlow.Notification.NotificationModule.AddPortFlowNotifications(builder.Services, serveApi:false);
        await using var worker = builder.Services.BuildServiceProvider();
        Assert.Null(worker.GetService<Microsoft.AspNetCore.SignalR.IHubContext<NotificationHub>>());
        var dispatcher = worker.GetRequiredService<EventPublicationDispatcher>();
        await dispatcher.StartAsync(default);
        try
        {
            await using var scope = worker.CreateAsyncScope();
            var e = new DocumentApproved(Metadata(), Guid.NewGuid(), "DEMO", Guid.NewGuid(), SeedUser.SALESMGR.Id, false, DocumentSummary.Empty());
            await scope.ServiceProvider.GetRequiredService<PortFlow.Notification.Application.DocumentApprovedNotificationHandler>().HandleAsync(e, default);
            var frame = await Receive(socket);
            Assert.Contains("NotificationCreated", frame);
        }
        finally { await dispatcher.StopAsync(default); }
    }

    [Fact]
    public async Task RollbackLeavesNeitherNotificationsNorCreatedPublications()
    {
        var recipient = Guid.NewGuid(); var e = new DocumentApproved(Metadata(), Guid.NewGuid(), "DEMO", Guid.NewGuid(), recipient, false, DocumentSummary.Empty());
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetRequiredService<PortFlow.Notification.Application.DocumentApprovedNotificationHandler>();
        await Assert.ThrowsAsync<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<ITransactionRunner>().ExecuteAsync(async ct =>
        { await handler.HandleAsync(e, ct); throw new InvalidOperationException("rollback"); }));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM notification.notification WHERE recipient_user_id=@recipient", new { recipient }));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM shared.event_publication WHERE event_type LIKE '%NotificationCreated,%' AND serialized_event::jsonb->>'recipientUserId'=@recipient", new { recipient=recipient.ToString() }));
    }

    [Fact]
    public async Task HubRequiresJwtAndRejectsQueryTokensOutsideTransports()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await Anonymous.PostAsync(NotificationHub.Path+"/negotiate?negotiateVersion=1", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Anonymous.GetAsync("/api/v1/notifications?access_token="+Uri.EscapeDataString(TestJwtIssuer.Bearer(SeedUser.ADMIN).Split(' ')[1]))).StatusCode);
    }

    [Fact]
    public async Task BrowserWebSocketQueryAccessTokenAuthenticatesAndReceivesNotifications()
    {
        var token = TestJwtIssuer.Bearer(SeedUser.SALES01).Split(' ')[1];
        var client = Fixture.App.Server.CreateWebSocketClient();
        using var socket = await client.ConnectAsync(
            new Uri("ws://localhost" + NotificationHub.Path + "?access_token=" + Uri.EscapeDataString(token)), default);
        await socket.SendAsync(Encoding.UTF8.GetBytes("{\"protocol\":\"json\",\"version\":1}\u001e"),
            WebSocketMessageType.Text, true, default);
        var handshake = await Receive(socket);
        Assert.Contains("{}", handshake);

        var source = Metadata();
        var e = new DocumentApproved(source, Guid.NewGuid(), "CONTRACT", Guid.NewGuid(), SeedUser.SALES01.Id, false, DocumentSummary.Empty());
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        var tx = scope.ServiceProvider.GetRequiredService<ITransactionRunner>();
        var handler = scope.ServiceProvider.GetRequiredService<PortFlow.Notification.Application.DocumentApprovedNotificationHandler>();
        await tx.ExecuteAsync(ct => handler.HandleAsync(e, ct));

        var frame = await Receive(socket);
        Assert.Contains("NotificationCreated", frame);
    }

    [Fact]
    public void WorkerRegistersTopologyButNeverConsumesRealtimeQueue()
    {
        var services = new ServiceCollection();
        PortFlow.Notification.NotificationModule.AddPortFlowNotifications(services, serveApi:false);
        Assert.Contains(services, d => d.ImplementationInstance is ConsumerQueue q && q.Name==NotificationRealtimeConsumer.Queue);
        Assert.DoesNotContain(services, d => d.ImplementationInstance is RabbitListenerRegistration r && r.Queue==NotificationRealtimeConsumer.Queue);
    }
}
