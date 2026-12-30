using NodaTime;

using PortFlow.Shared.Time;
namespace PortFlow.Tests.Contract;

internal sealed class ContractTestClock : IBusinessClock
{
    public int OffsetDays { get; set; }
    public DateTimeZone Zone => IBusinessClock.DefaultZone;
    public Instant Now() => SystemClock.Instance.GetCurrentInstant() + Duration.FromDays(OffsetDays);
}