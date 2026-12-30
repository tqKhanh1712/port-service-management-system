using NodaTime;

namespace PortFlow.Host.F11;

/// <summary>Identity of a contract reminder cycle and its exact reminder milestone.</summary>
public readonly record struct ContractReminderKey(Guid ContractId, LocalDate EffectiveTo, int ReminderThreshold);

/// <summary>Pure, business-date-based eligibility for contract expiry reminders.</summary>
public static class ContractReminderPolicy
{
    public const int RecoveryWindowDays = 7;

    public static readonly IReadOnlyList<int> Thresholds = Array.AsReadOnly(new[] { 30, 15, 7 });

    public static ContractReminderKey? SelectReminder(Guid contractId, LocalDate effectiveTo, LocalDate businessDate)
    {
        var daysLeft = Period.Between(businessDate, effectiveTo, PeriodUnits.Days).Days;
        if (daysLeft <= 0)
            return null;

        // The smallest due threshold is today's exact match or the most recent missed one.
        for (var i = Thresholds.Count - 1; i >= 0; i--)
        {
            var threshold = Thresholds[i];
            if (daysLeft <= threshold && threshold - daysLeft <= RecoveryWindowDays)
                return new ContractReminderKey(contractId, effectiveTo, threshold);
        }
        return null;
    }

    public static ContractReminderKey? EligibleReminder(Guid contractId, LocalDate effectiveTo, LocalDate businessDate)
    {
        var daysLeft = Period.Between(businessDate, effectiveTo, PeriodUnits.Days).Days;
        return daysLeft is 30 or 15 or 7
            ? new ContractReminderKey(contractId, effectiveTo, daysLeft)
            : null;
    }
}
