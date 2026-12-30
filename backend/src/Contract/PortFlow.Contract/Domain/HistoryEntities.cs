using NodaTime;

using PortFlow.Shared.Id;

namespace PortFlow.Contract.Domain;

public sealed class ContractServiceLine
{
    public Guid Id { get; private set; }
    public string ServiceCode { get; private set; } = "";
    public bool Mandatory { get; private set; }
    public LocalDate? ValidFrom { get; private set; }
    public Guid? SourceAddendumId { get; private set; }

    private ContractServiceLine()
    {
    }

    public ContractServiceLine(string code, bool mandatory, LocalDate? from, Guid? source)
    {
        Id = UuidV7.Next();
        ServiceCode = code;
        Mandatory = mandatory;
        ValidFrom = from;
        SourceAddendumId = source;
    }

    internal void ChangeMandatory(bool value) => Mandatory = value;
    public bool AppliesOn(LocalDate date) => ValidFrom is null || date >= ValidFrom.Value;
}

public sealed class ContractTerms
{
    public Guid Id { get; private set; }
    public Guid ContractId { get; private set; }
    public LocalDate ValidFrom { get; private set; }
    public LocalDate EffectiveTo { get; private set; }
    public int PaymentDays { get; private set; }
    public string PaymentMethod { get; private set; } = "";
    public string? PaymentNote { get; private set; }
    public string? ServiceTerms { get; private set; }
    public Guid? SourceAddendumId { get; private set; }
    public Instant CreatedAt { get; private set; }
    public long? ApplySequence { get; private set; }

    public static ContractTerms SnapshotOf(Contract c, LocalDate from, Guid? source, Instant now, long sequence = 0) => new()
    {
        Id = UuidV7.Next(),
        ContractId = c.Id,
        ValidFrom = from,
        EffectiveTo = c.EffectiveTo,
        PaymentDays = c.PaymentDays,
        PaymentMethod = c.PaymentMethod,
        PaymentNote = c.PaymentNote,
        ServiceTerms = c.ServiceTerms,
        SourceAddendumId = source,
        CreatedAt = now,
        ApplySequence = sequence
    };

    internal static ContractTerms Checkpoint(Guid id, LocalDate from, LocalDate to, PaymentTerms payment, string? serviceTerms, Guid source, Instant now, long sequence) => new()
    { Id = UuidV7.Next(), ContractId = id, ValidFrom = from, EffectiveTo = to, PaymentDays = payment.PaymentDays, PaymentMethod = payment.Method, PaymentNote = payment.Note, ServiceTerms = serviceTerms, SourceAddendumId = source, CreatedAt = now, ApplySequence = sequence };
}

public sealed class ContractVersion
{
    public Guid Id { get; private set; }
    public Guid ContractId { get; private set; }
    public int Revision { get; private set; }
    public string SnapshotJson { get; private set; } = "{}";
    public Instant SubmittedAt { get; private set; }
    public Guid SubmittedBy { get; private set; }

    private ContractVersion()
    {
    }

    public ContractVersion(Guid contractId, int revision, string snapshotJson, Instant submittedAt, Guid submittedBy)
    {
        Id = UuidV7.Next();
        ContractId = contractId;
        Revision = revision;
        SnapshotJson = snapshotJson;
        SubmittedAt = submittedAt;
        SubmittedBy = submittedBy;
    }
}