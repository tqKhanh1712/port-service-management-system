using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using PortFlow.Shared.Events;
using PortFlow.Shared.Messaging;
using PortFlow.Shared.Outbox;
using PortFlow.Shared.Persistence;
using PortFlow.Tests.Support;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace PortFlow.Tests.Shared.Messaging;

[Externalized("portflow.events::shared-reliability.mandatory-routing", Mandatory = true)]
public sealed record MandatoryProbe(EventMetadata Metadata) : IDomainEvent;

public sealed class MandatoryRoutingIT(IntegrationFixture fixture) : IntegrationTest(fixture)
{
    private static MandatoryProbe Probe() => new(new(Guid.NewGuid(), SystemClock.Instance.GetCurrentInstant(), Guid.NewGuid(), "test", "test"));

    [Fact]
    public async Task ReturnDoesNotCompletePublicationAndRetryAfterBindingRecovers()
    {
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var provider = services.GetRequiredService<RabbitConnectionProvider>();
        var connection = await provider.GetConnectionAsync(default);
        await using var channel = await connection.CreateChannelAsync();
        var externalizer = services.GetRequiredService<RabbitEventExternalizer>();
        var target = new ExternalizedAttribute("portflow.events::shared-reliability.mandatory-routing") { Mandatory = true };
        var direct = await Assert.ThrowsAnyAsync<PublishException>(() => externalizer.PublishAsync(Probe(), target, default));
        Assert.True(direct.IsReturn);
        var e = Probe();
        await services.GetRequiredService<ITransactionRunner>().ExecuteAsync(ct => services.GetRequiredService<DomainEventPublisher>().PublishAsync(e, ct));
        await Eventually.UntilAsync(async () => await CountAsync("SELECT count(*) FROM shared.event_publication WHERE serialized_event LIKE @id AND status='FAILED' AND completion_date IS NULL", new { id = "%"+e.Metadata.EventId+"%" }) == 1, TimeSpan.FromSeconds(10));
        var queue = "q.test.mandatory-"+Guid.NewGuid().ToString("N");
        await channel.QueueDeclareAsync(queue, durable: false, exclusive: true, autoDelete: true);
        await channel.QueueBindAsync(queue, RabbitTopology.EventsExchange, "shared-reliability.mandatory-routing");
        await services.GetRequiredService<IncompleteEventPublications>().ResubmitOlderThanAsync(TimeSpan.Zero, default);
        await Eventually.UntilAsync(async () => await CountAsync("SELECT count(*) FROM shared.event_publication WHERE serialized_event LIKE @id AND completion_date IS NOT NULL", new { id = "%"+e.Metadata.EventId+"%" }) == 1, TimeSpan.FromSeconds(10));
        var received = await channel.BasicGetAsync(queue, autoAck: true);
        Assert.NotNull(received); Assert.Equal(e.Metadata.EventId.ToString(), received.BasicProperties.MessageId);
        // Exercise real return/confirm ordering again on the reused publisher channel.
        await channel.QueueUnbindAsync(queue, RabbitTopology.EventsExchange, "shared-reliability.mandatory-routing");
        var returnedAgain = await Assert.ThrowsAnyAsync<PublishException>(() => externalizer.PublishAsync(Probe(), target, default));
        Assert.True(returnedAgain.IsReturn);
    }

    [Fact]
    public async Task NonMandatoryUnroutableStillSucceedsForCompatibility()
    {
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<RabbitEventExternalizer>().PublishAsync(Probe(),
            new ExternalizedAttribute("portflow.events::shared-reliability.nonmandatory-unbound-"+Guid.NewGuid().ToString("N")), default);
    }
    [Fact]
    public async Task ApiSelectionStartsOnlyChosenConsumerOnRealBroker()
    {
        var services = Fixture.App.Services;
        var provider = services.GetRequiredService<RabbitConnectionProvider>();
        var connection = await provider.GetConnectionAsync(default);
        await using var channel = await connection.CreateChannelAsync();
        var chosen = "q.notification-realtime-" + Guid.NewGuid().ToString("N");
        var unrelated = "q.unrelated-worker-" + Guid.NewGuid().ToString("N");
        await channel.QueueDeclareAsync(chosen, durable: false, exclusive: true, autoDelete: true);
        await channel.QueueDeclareAsync(unrelated, durable: false, exclusive: true, autoDelete: true);
        var options = new PortFlow.Shared.Config.PortFlowOptions();
        options.Rabbit.Listener.AutoStartup = false;
        options.Rabbit.Listener.EnabledQueues = [chosen];
        var registrations = new[] {
            new RabbitListenerRegistration(chosen, typeof(MandatoryProbe), typeof(StartupProbeConsumer), null),
            new RabbitListenerRegistration(unrelated, typeof(MandatoryProbe), typeof(StartupProbeConsumer), null) };
        using var host = new RabbitListenerHostedService(registrations, provider,
            services.GetRequiredService<IServiceScopeFactory>(), Microsoft.Extensions.Options.Options.Create(options),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<RabbitListenerHostedService>.Instance);
        await host.StartAsync(default);
        try
        {
            await Eventually.UntilAsync(async () => (await channel.QueueDeclarePassiveAsync(chosen)).ConsumerCount == 1, TimeSpan.FromSeconds(10));
            Assert.Equal(0u, (await channel.QueueDeclarePassiveAsync(unrelated)).ConsumerCount);
        }
        finally { await host.StopAsync(default); }
    }

    private sealed class StartupProbeConsumer : IEventConsumer<MandatoryProbe>
    {
        public Task HandleAsync(MandatoryProbe e, CancellationToken ct) => Task.CompletedTask;
    }
}
