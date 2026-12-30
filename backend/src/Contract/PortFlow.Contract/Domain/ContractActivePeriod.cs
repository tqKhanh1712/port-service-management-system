using NodaTime;

using PortFlow.Shared.Domain;
using PortFlow.Shared.Id;
namespace PortFlow.Contract.Domain;

public sealed class ContractActivePeriod
{
    public Guid Id { get; private set; }
    public Guid ContractId { get; private set; }
    public LocalDate ValidFrom { get; private set; }
    public LocalDate ValidTo { get; private set; }
    public string Reason { get; private set; } = "";
    public Guid? SourceAddendumId { get; private set; }
    public Instant RecordedAt { get; private set; }
    private ContractActivePeriod() { }
    public ContractActivePeriod(Guid contractId, LocalDate from, LocalDate to, string reason, Guid? source, Instant now)
    {
        if (from > to) throw new DomainException(ContractErrorCode.CTR_INVALID_STATE, "Invalid active period");
        Id = UuidV7.Next(); ContractId = contractId; ValidFrom = from; ValidTo = to; Reason = reason; SourceAddendumId = source; RecordedAt = now;
    }
    internal void Extend(LocalDate to) { if (to > ValidTo) ValidTo = to; }
    internal void Close(LocalDate day) { if (day < ValidFrom) throw new DomainException(ContractErrorCode.CTR_INVALID_STATE, "Cancellation predates recorded activation"); if (day < ValidTo) ValidTo = day; }
}