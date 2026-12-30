using PortFlow.Shared.Config;
using PortFlow.Shared.Events;

namespace PortFlow.Tests.Shared.Messaging;

public sealed class RoutingOptionsTests
{
    [Fact]
    public void ExistingEventsRemainNonMandatory() => Assert.False(new ExternalizedAttribute("portflow.events::existing").Mandatory);

    [Fact]
    public void MandatoryIsExplicitOptIn() => Assert.True(new ExternalizedAttribute("portflow.events::notification.created") { Mandatory = true }.Mandatory);

    [Fact]
    public void ApiStartsOnlyExplicitQueue()
    {
        var settings = new PortFlowOptions.ListenerOptions { AutoStartup = false, EnabledQueues = ["q.notification-realtime"] };
        Assert.True(settings.ShouldStart("q.notification-realtime"));
        Assert.False(settings.ShouldStart("q.unrelated-worker"));
        Assert.False(settings.ShouldStart("Q.NOTIFICATION-REALTIME"));
        Assert.False(new PortFlowOptions.ListenerOptions { AutoStartup = false }.ShouldStart("q.notification-realtime"));
    }

    [Fact]
    public void WorkerDefaultStillStartsAllRegisteredConsumers()
    {
        var settings = new PortFlowOptions.ListenerOptions();
        Assert.True(settings.ShouldStart("q.worker"));
        Assert.True(settings.ShouldStart("q.notification-realtime"));
    }
}
