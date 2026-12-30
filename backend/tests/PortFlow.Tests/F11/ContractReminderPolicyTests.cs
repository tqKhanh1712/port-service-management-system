using NodaTime;
using PortFlow.Host.F11;

namespace PortFlow.Tests.F11;

public class ContractReminderPolicyTests
{
    private static readonly Guid ContractId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly LocalDate BusinessDate = new(2026, 11, 18);

    [Theory]
    [InlineData(30)]
    [InlineData(15)]
    [InlineData(7)]
    public void ExactThresholdProducesReminder(int days)
    {
        var expiry = BusinessDate.PlusDays(days);

        Assert.Equal(new ContractReminderKey(ContractId, expiry, days),
            ContractReminderPolicy.EligibleReminder(ContractId, expiry, BusinessDate));
    }

    [Theory]
    [InlineData(31)]
    [InlineData(29)]
    [InlineData(16)]
    [InlineData(14)]
    [InlineData(8)]
    [InlineData(6)]
    [InlineData(0)]
    [InlineData(-1)]
    public void NonThresholdDatesDoNotProduceReminder(int days)
    {
        Assert.Null(ContractReminderPolicy.EligibleReminder(
            ContractId, BusinessDate.PlusDays(days), BusinessDate));
    }

    [Fact]
    public void BusinessDateBoundaryUsesCalendarDaysAndNotElapsedHours()
    {
        var zone = DateTimeZoneProviders.Tzdb["Asia/Ho_Chi_Minh"];
        var expiry = new LocalDate(2026, 12, 18);
        var beforeMidnight = new LocalDateTime(2026, 11, 18, 23, 59).InZoneLeniently(zone).ToInstant();
        var afterMidnight = new LocalDateTime(2026, 11, 19, 0, 1).InZoneLeniently(zone).ToInstant();

        Assert.Equal(30, ContractReminderPolicy.EligibleReminder(
            ContractId, expiry, beforeMidnight.InZone(zone).Date)?.ReminderThreshold);
        Assert.Null(ContractReminderPolicy.EligibleReminder(
            ContractId, expiry, afterMidnight.InZone(zone).Date));
    }

    [Fact]
    public void RenewalChangesTheReminderCycleKey()
    {
        var first = ContractReminderPolicy.EligibleReminder(
            ContractId, BusinessDate.PlusDays(30), BusinessDate);
        var renewed = ContractReminderPolicy.EligibleReminder(
            ContractId, BusinessDate.PlusDays(45), BusinessDate.PlusDays(15));

        Assert.NotNull(first);
        Assert.NotNull(renewed);
        Assert.NotEqual(first, renewed);
    }

    [Fact]
    public void MissedRunDoesNotCatchUpOnTheNextDate()
    {
        var expiry = BusinessDate.PlusDays(30);

        Assert.NotNull(ContractReminderPolicy.EligibleReminder(ContractId, expiry, BusinessDate));
        Assert.Null(ContractReminderPolicy.EligibleReminder(ContractId, expiry, BusinessDate.PlusDays(1)));
    }

    [Fact]
    public void RepeatedEvaluationProducesTheSameIdempotencyKey()
    {
        var expiry = BusinessDate.PlusDays(15);
        var first = ContractReminderPolicy.EligibleReminder(ContractId, expiry, BusinessDate);
        var retried = ContractReminderPolicy.EligibleReminder(ContractId, expiry, BusinessDate);

        Assert.Equal(first, retried);
        Assert.Single(new HashSet<ContractReminderKey> { first!.Value, retried!.Value });
    }
}
