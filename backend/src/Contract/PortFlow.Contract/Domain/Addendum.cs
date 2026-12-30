using NodaTime;

using PortFlow.Shared.Domain;

namespace PortFlow.Contract.Domain;

public sealed class Addendum : AggregateRoot<Guid>
{
    public Guid ContractId { get; private set; }
    public string Number { get; private set; } = "";
    public int Seq { get; private set; }
    public AddendumType Type { get; private set; }
    public LocalDate EffectiveFrom { get; private set; }
    public string ChangesJson { get; private set; } = "{}";
    public AddendumChanges Changes => AddendumChangesJson.Read(ChangesJson);
    public AddendumStatus Status { get; private set; }
    public int Revision { get; private set; }
    public bool RequiresESign { get; private set; }
    public SigningState SigningState { get; private set; } = SigningState.NOT_REQUIRED;
    public Guid? SubmitterId { get; private set; }
    public Instant? AppliedAt { get; private set; }
    public string? SubmitConfigSnapshot { get; private set; }
    internal void CaptureSubmitConfig(string json) => SubmitConfigSnapshot = json;
    public string? CancelReason { get; private set; }
    public Instant CreatedAt { get; private set; }
    public Guid CreatedBy { get; private set; }
    public Instant UpdatedAt { get; private set; }
    public Guid UpdatedBy { get; private set; }

    private Addendum()
    {
    }

    public static Addendum CreateDraft(Guid id, Contract contract, int seq, LocalDate from, AddendumChanges changes, Guid actor, Instant now)
    {
        var a = new Addendum
        {
            Id = id,
            ContractId = contract.Id,
            Seq = seq,
            Number = contract.Number + "/PL-" + seq.ToString("D2"),
            Type = changes.Type,
            Status = AddendumStatus.DRAFT,
            CreatedAt = now,
            CreatedBy = actor
        };
        a.Apply(from, changes, actor, now);
        return a;
    }

    public void Update(LocalDate from, AddendumChanges changes, Guid actor, Instant now)
    {
        if (!Status.Editable())
            throw new DomainException(AddendumErrorCode.ADD_NOT_EDITABLE);
        if (changes.Type != Type)
            throw new DomainException(AddendumErrorCode.ADD_INVALID_CHANGES, "Addendum type cannot be changed");
        Apply(from, changes, actor, now);
    }

    public void Submit(Guid actor, Instant now)
    {
        Require(Status.Editable(), "submit");
        Revision++;
        Status = AddendumStatus.SUBMITTED;
        SubmitterId = actor;
        Touch(actor, now);
    }

    public void MarkUnderReview(Instant now)
    {
        Require(Status is AddendumStatus.SUBMITTED or AddendumStatus.UNDER_REVIEW, "start approval");
        Status = AddendumStatus.UNDER_REVIEW;
        UpdatedAt = now;
    }

    internal void MarkApproved(Instant now, bool requiresESign = false)
    {
        Require(Status is AddendumStatus.SUBMITTED or AddendumStatus.UNDER_REVIEW, "approve");
        Status = AddendumStatus.APPROVED;
        RequiresESign = requiresESign;
        SigningState = requiresESign ? SigningState.PENDING : SigningState.NOT_REQUIRED;
        UpdatedAt = now;
    }

    internal void BeginSigning(Instant now)
    {
        Require(Status == AddendumStatus.APPROVED && RequiresESign && SigningState != SigningState.SIGNED, "begin signing");
        SigningState = SigningState.IN_PROGRESS;
        UpdatedAt = now;
    }

    internal void MarkSigned(Instant now)
    {
        Require(Status == AddendumStatus.APPROVED && RequiresESign, "mark signed");
        SigningState = SigningState.SIGNED;
        UpdatedAt = now;
    }

    internal void FailSigning(Instant now)
    {
        Require(Status == AddendumStatus.APPROVED && RequiresESign && SigningState != SigningState.SIGNED, "fail signing");
        SigningState = SigningState.FAILED;
        UpdatedAt = now;
    }

    public void MarkRejected(Instant now)
    {
        Require(Status is AddendumStatus.SUBMITTED or AddendumStatus.UNDER_REVIEW, "reject");
        Status = AddendumStatus.REJECTED;
        UpdatedAt = now;
    }

    public void MarkRevisionRequested(Instant now)
    {
        Require(Status is AddendumStatus.SUBMITTED or AddendumStatus.UNDER_REVIEW, "request revision");
        Status = AddendumStatus.REVISION_REQUESTED;
        UpdatedAt = now;
    }

    public bool IsDue(LocalDate today) => Status == AddendumStatus.APPROVED && (!RequiresESign || SigningState == SigningState.SIGNED) && EffectiveFrom <= today;
    public void MarkApplied(Instant now)
    {
        Require(Status == AddendumStatus.APPROVED, "apply");
        Status = AddendumStatus.APPLIED;
        AppliedAt = now;
        UpdatedAt = now;
    }

    public void Cancel(string? reason, Guid actor, Instant now)
    {
        Require(Status is AddendumStatus.DRAFT or AddendumStatus.SUBMITTED or AddendumStatus.UNDER_REVIEW or AddendumStatus.REVISION_REQUESTED or AddendumStatus.APPROVED, "cancel");
        Status = AddendumStatus.CANCELLED;
        CancelReason = string.IsNullOrWhiteSpace(reason) ? "Hủy" : reason.Trim();
        Touch(actor, now);
    }

    public Dictionary<string, object?> ContextVars(Contract c)
    {
        var vars = c.ContextVars();
        vars["addendumType"] = Type.ToString();
        return vars;
    }

    private void Apply(LocalDate from, AddendumChanges changes, Guid actor, Instant now)
    {
        changes.Validate();
        EffectiveFrom = from;
        ChangesJson = AddendumChangesJson.Write(changes);
        Touch(actor, now);
    }

    private void Touch(Guid actor, Instant now)
    {
        UpdatedAt = now;
        UpdatedBy = actor;
    }

    private void Require(bool ok, string action)
    {
        if (!ok)
            throw new DomainException(AddendumErrorCode.ADD_INVALID_STATE, $"Cannot {action} addendum in status {Status}");
    }
}