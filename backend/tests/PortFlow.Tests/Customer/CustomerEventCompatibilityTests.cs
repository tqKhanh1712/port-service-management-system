using System.Text.Json;
using NodaTime;
using PortFlow.Customer.Api;
using PortFlow.Customer.Api.Events;
using PortFlow.Shared.Config;
using PortFlow.Shared.Events;

namespace PortFlow.Tests.Customer;

public sealed class CustomerEventCompatibilityTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Old_suspension_publications_accept_missing_or_null_snapshots(bool explicitNulls)
    {
        const string legacy = """
            {"metadata":{"eventId":"0192f0a0-0000-7000-8000-000000000001",
            "occurredAt":"2026-10-18T00:00:00Z","actorId":"0192f0a1-0000-7000-8000-000000000001",
            "actorName":"Sales","correlationId":"legacy-replay"},
            "customerId":"0192f0b0-0000-7000-8000-000000000001","code":"KH000001","reason":"Pending reconciliation"}
            """;
        var payload = explicitNulls ? legacy.TrimEnd()[..^1] + ",\"before\":null,\"after\":null}" : legacy;
        var replay = JsonSerializer.Deserialize<CustomerSuspended>(payload, JsonConfig.Options)!;
        Assert.Equal(Guid.Parse("0192f0b0-0000-7000-8000-000000000001"), replay.CustomerId);
        Assert.Equal("legacy-replay", replay.Metadata.CorrelationId);
        Assert.Null(replay.Before);
        Assert.Null(replay.After);
    }

    [Fact]
    public void New_suspension_publications_preserve_both_snapshots()
    {
        var now = Instant.FromUtc(2026, 10, 18, 0, 0);
        var actor = Guid.NewGuid();
        var before = new CustomerSnapshot(Guid.NewGuid(), "KH000001", "Customer", "0101234567", "Address",
            new("Representative", "Director"), [], "ACTIVE", null, Guid.NewGuid(), 0, now, actor, now, actor);
        var after = before with { Status = "SUSPENDED", StatusReason = "Pending reconciliation", Version = 1 };
        var source = new CustomerSuspended(new EventMetadata(Guid.NewGuid(), now, actor, "Sales", "new-event"),
            before.Id, before.Code, after.StatusReason!, before, after);

        var replay = JsonSerializer.Deserialize<CustomerSuspended>(JsonSerializer.Serialize(source, JsonConfig.Options), JsonConfig.Options)!;

        Assert.Equal("ACTIVE", replay.Before!.Status);
        Assert.Equal("SUSPENDED", replay.After!.Status);
        Assert.Equal(1, replay.After.Version);
        Assert.Equal(before.Representative, replay.After.Representative);
        Assert.Equal(before.Address, replay.After.Address);
    }
}
