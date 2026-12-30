using Dapper;
using NodaTime;
using PortFlow.Notification.Events;
using PortFlow.Shared.Events;
using PortFlow.Shared.Outbox;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Security;

namespace PortFlow.Host.F11;

internal sealed class ReminderScanEndedException() : InvalidOperationException("Contract reminder scan ended before commit.");

public interface IContractReminderWriter
{
    Task<bool> TryPublishAsync(ContractReminderKey scanned, LocalDate businessDate, CancellationToken ct = default, Func<bool>? isScanCurrent = null);
}

public sealed class ContractReminderWriter(
    ITransactionRunner transactions,
    DbSession session,
    DomainEventPublisher events,
    EventMetadataFactory metadata,
    IEnumerable<DomainEventListenerRegistration> listeners) : IContractReminderWriter
{
    public Task<bool> TryPublishAsync(ContractReminderKey scanned, LocalDate businessDate, CancellationToken ct = default, Func<bool>? isScanCurrent = null) =>
        transactions.ExecuteAsync(async token =>
        {
            var candidate = await RevalidateForUpdateAsync(scanned.ContractId, businessDate, token);
            if (isScanCurrent?.Invoke() == false)
                throw new ReminderScanEndedException();

            if (candidate is null ||
                ContractReminderPolicy.SelectReminder(candidate.ContractId, candidate.EffectiveTo, businessDate) != scanned)
                return false;

            // Shared creates outbox rows only for registered targets. Never claim a reminder without one.
            if (!listeners.Any(listener => listener.EventType.IsAssignableFrom(typeof(ContractExpiringSoon))))
                throw new InvalidOperationException("ContractExpiringSoon requires a registered domain event listener.");

            var eventMetadata = metadata.Create(SystemUser.Instance);
            var connection = await session.OpenAsync(token);
            var inserted = await connection.ExecuteAsync(new CommandDefinition("""
                INSERT INTO scheduler.contract_reminder (contract_id, effective_to, reminder_threshold, event_id)
                SELECT @ContractId, @EffectiveTo, @ReminderThreshold, @EventId
                WHERE NOT EXISTS (
                    SELECT 1 FROM scheduler.contract_reminder
                    WHERE contract_id = @ContractId AND effective_to = @EffectiveTo
                      AND reminder_threshold <= @ReminderThreshold
                )
                ON CONFLICT (contract_id, effective_to, reminder_threshold) DO NOTHING
                """, new
            {
                scanned.ContractId,
                scanned.EffectiveTo,
                ReminderThreshold = (short)scanned.ReminderThreshold,
                eventMetadata.EventId
            }, session.Transaction, cancellationToken: token));
            if (inserted == 0)
                return false;

            await events.PublishAsync(new ContractExpiringSoon(eventMetadata, candidate.ContractId, candidate.Number,
                candidate.EffectiveTo, scanned.ReminderThreshold, candidate.OwnerId, candidate.DaysLeft), token);
            if (isScanCurrent?.Invoke() == false)
                throw new ReminderScanEndedException();
            return true;
        }, ct);

    private async Task<Candidate?> RevalidateForUpdateAsync(Guid contractId, LocalDate businessDate, CancellationToken ct)
    {
        var connection = await session.OpenAsync(ct);
        var locked = await connection.ExecuteScalarAsync<Guid?>(new CommandDefinition(
            "SELECT id FROM contract.contract WHERE id=@contractId FOR NO KEY UPDATE",
            new { contractId }, session.Transaction, cancellationToken: ct));
        if (locked is null)
            return null;
        var row = await connection.QuerySingleOrDefaultAsync<CandidateRow>(new CommandDefinition("""
            SELECT c.id AS ContractId, c.number AS Number, c.effective_to AS EffectiveTo,
                   COALESCE(c.submitter_id, c.created_by) AS OwnerId
            FROM contract.contract c
            WHERE c.id=@contractId
              AND c.status='ACTIVE'
              AND c.effective_from <= @businessDate
              AND c.effective_to > @businessDate
              AND c.effective_to <= @horizon
              AND (NOT c.requires_esign OR c.signing_state='SIGNED')
              AND EXISTS (
                  SELECT 1 FROM contract.contract_active_period p
                  WHERE p.contract_id=c.id AND p.valid_from<=@businessDate AND p.valid_to>=@businessDate)
              AND NOT EXISTS (
                  SELECT 1 FROM contract.addendum a
                  WHERE a.contract_id=c.id AND a.type='EXTENSION'
                    AND a.status='APPROVED' AND a.effective_from<=@businessDate)
            """, new { contractId, businessDate, horizon = businessDate.PlusDays(30) },
            session.Transaction, cancellationToken: ct));
        if (row is null)
            return null;
        var daysLeft = Period.Between(businessDate, row.EffectiveTo, PeriodUnits.Days).Days;
        return new Candidate(row.ContractId, row.Number, row.EffectiveTo, row.OwnerId, daysLeft);
    }

    private sealed record CandidateRow(Guid ContractId, string Number, LocalDate EffectiveTo, Guid OwnerId);
    private sealed record Candidate(Guid ContractId, string Number, LocalDate EffectiveTo, Guid OwnerId, int DaysLeft);
}
