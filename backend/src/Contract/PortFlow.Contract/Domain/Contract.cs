using NodaTime;

using PortFlow.Shared.Domain;

namespace PortFlow.Contract.Domain;

public enum ContractStatus
{
    DRAFT,
    SUBMITTED,
    UNDER_REVIEW,
    REVISION_REQUESTED,
    APPROVED,
    ACTIVE,
    EXPIRED,
    REJECTED,
    CANCELLED
}

public enum SigningState
{
    NOT_REQUIRED,
    PENDING,
    IN_PROGRESS,
    SIGNED,
    FAILED
}

public enum AddendumStatus
{
    DRAFT,
    SUBMITTED,
    UNDER_REVIEW,
    REVISION_REQUESTED,
    APPROVED,
    APPLIED,
    REJECTED,
    CANCELLED
}

public enum AddendumType
{
    PRICE_CHANGE,
    EXTENSION,
    PAYMENT_TERMS,
    SERVICE_ADDITION
}

public static class States
{
    public static bool Editable(this ContractStatus s) => s is ContractStatus.DRAFT or ContractStatus.REVISION_REQUESTED;
    public static bool InReview(this ContractStatus s) => s is ContractStatus.SUBMITTED or ContractStatus.UNDER_REVIEW or ContractStatus.REVISION_REQUESTED;
    public static bool Editable(this AddendumStatus s) => s is AddendumStatus.DRAFT or AddendumStatus.REVISION_REQUESTED;
    public static bool InReview(this AddendumStatus s) => s is AddendumStatus.SUBMITTED or AddendumStatus.UNDER_REVIEW or AddendumStatus.REVISION_REQUESTED;
}

public sealed record ExtensionPolicy(int MaxDaysBeforeExpiry, int MaxDaysAfterExpiry)
{
    public static readonly ExtensionPolicy Default = new(90, 30);
}

public sealed record PaymentTerms
{
    public int PaymentDays { get; }
    public string Method { get; }
    public string? Note { get; }

    public PaymentTerms(int paymentDays, string method, string? note)
    {
        if (paymentDays is < 0 or > 365)
            throw new DomainException(SysErrorCode.SYS_VALIDATION, "Payment days must be between 0 and 365");
        if (string.IsNullOrWhiteSpace(method))
            throw new DomainException(SysErrorCode.SYS_VALIDATION, "Payment method is missing");
        PaymentDays = paymentDays;
        Method = method;
        Note = note;
    }
}

public sealed record ServiceRequest
{
    public string ServiceCode { get; }
    public bool Mandatory { get; }

    [System.Text.Json.Serialization.JsonConstructor]
    public ServiceRequest(string serviceCode, bool mandatory)
    {
        ServiceCode = serviceCode?.Trim().ToUpperInvariant()!;
        Mandatory = mandatory;
    }

    public ServiceRequest(string serviceCode, bool? mandatory) : this(serviceCode, mandatory == true)
    {
    }
}

public sealed record ContractDraft(Guid CustomerId, string Title, LocalDate EffectiveFrom, LocalDate EffectiveTo, decimal Value, string Currency, PaymentTerms PaymentTerms, string? ServiceTerms, IReadOnlyList<ServiceRequest> Services)
{
    public void Validate()
    {
        if (CustomerId == Guid.Empty || string.IsNullOrWhiteSpace(Title) || Title.Length > 255 || PaymentTerms is null)
            throw new DomainException(SysErrorCode.SYS_VALIDATION, "Missing customer, title (1..255), term, value or payment terms");
        if (EffectiveFrom > EffectiveTo)
            throw new DomainException(ContractErrorCode.CTR_INVALID_DATE_RANGE, $"Start date {EffectiveFrom} is after end date {EffectiveTo}");
        if (Value < 0 || ((decimal.GetBits(Value)[3] >> 16) & 255) > 2)
            throw new DomainException(SysErrorCode.SYS_VALIDATION, "Contract value must be ≥ 0, with at most 2 decimal places");
        if (Currency is not ("VND" or "USD"))
            throw new DomainException(SysErrorCode.SYS_VALIDATION, "Currency must be one of VND, USD");
        if (Services.Any(s => string.IsNullOrWhiteSpace(s.ServiceCode)))
            throw new DomainException(SysErrorCode.SYS_VALIDATION, "Service code is required");
        if (Services.Select(s => s.ServiceCode).Distinct().Count() != Services.Count)
            throw new DomainException(SysErrorCode.SYS_VALIDATION, "Service list contains duplicate codes");
    }
}

public sealed class Contract : AggregateRoot<Guid>
{
    public string Number { get; private set; } = "";
    public Guid CustomerId { get; private set; }
    public string Title { get; private set; } = "";
    public LocalDate EffectiveFrom { get; private set; }
    public LocalDate EffectiveTo { get; private set; }
    public decimal Value { get; private set; }
    public string Currency { get; private set; } = "VND";
    public int PaymentDays { get; private set; }
    public string PaymentMethod { get; private set; } = "";
    public string? PaymentNote { get; private set; }
    public string? ServiceTerms { get; private set; }
    public ContractStatus Status { get; private set; }
    public int Revision { get; private set; }
    public bool RequiresESign { get; private set; }
    public SigningState SigningState { get; private set; }
    public Guid? SupersedesContractId { get; private set; }
    public Guid OwnerDepartmentId { get; private set; }
    public Guid? SubmitterId { get; private set; }
    public Instant? ApprovedAt { get; private set; }
    public Instant? ActivatedAt { get; private set; }
    public Instant? SignedAt { get; private set; }
    public Instant? CancelledAt { get; private set; }
    public LocalDate? CancelledOn { get; private set; }
    internal void PinSigningRequirement(bool required) { Require(Status.Editable(), "pin signing requirement"); RequiresESign = required; }
    public string? CancelReason { get; private set; }
    public Instant CreatedAt { get; private set; }
    public Guid CreatedBy { get; private set; }
    public Instant UpdatedAt { get; private set; }
    public Guid UpdatedBy { get; private set; }

    private readonly List<ContractServiceLine> _services = [];
    public IReadOnlyList<ContractServiceLine> Services => _services.OrderBy(s => s.ServiceCode, StringComparer.Ordinal).ToList().AsReadOnly();
    public PaymentTerms PaymentTerms => new(PaymentDays, PaymentMethod, PaymentNote);

    private Contract()
    {
    }

    public static Contract CreateDraft(Guid id, string number, ContractDraft draft, Guid department, bool requiresESign, Guid actor, Instant now)
    {
        var c = new Contract
        {
            Id = id,
            Number = number,
            Status = ContractStatus.DRAFT,
            RequiresESign = requiresESign,
            SigningState = SigningState.NOT_REQUIRED,
            OwnerDepartmentId = department,
            CreatedAt = now,
            CreatedBy = actor
        };
        c.Apply(draft, actor, now);
        return c;
    }

    public void Update(ContractDraft draft, Guid actor, Instant now)
    {
        if (!Status.Editable())
            throw new DomainException(ContractErrorCode.CTR_NOT_EDITABLE, $"Contract is {Status}, can only be edited in Draft or Revision Requested");
        Apply(draft, actor, now);
    }

    public void Submit(Guid actor, Instant now)
    {
        Require(Status.Editable(), "submit");
        Revision++;
        Status = ContractStatus.SUBMITTED;
        SubmitterId = actor;
        Touch(actor, now);
    }

    public void MarkUnderReview(Instant now)
    {
        Require(Status is ContractStatus.SUBMITTED or ContractStatus.UNDER_REVIEW, "start approval");
        Status = ContractStatus.UNDER_REVIEW;
        UpdatedAt = now;
    }

    internal void MarkApproved(bool requiresESignNow, Instant now)
    {
        Require(Status is ContractStatus.SUBMITTED or ContractStatus.UNDER_REVIEW, "approve");
        Status = ContractStatus.APPROVED;
        RequiresESign = requiresESignNow;
        SigningState = requiresESignNow ? SigningState.PENDING : SigningState.NOT_REQUIRED;
        ApprovedAt = now;
        UpdatedAt = now;
    }

    public void MarkRejected(Instant now)
    {
        Require(Status is ContractStatus.SUBMITTED or ContractStatus.UNDER_REVIEW, "reject");
        Status = ContractStatus.REJECTED;
        UpdatedAt = now;
    }

    public void MarkRevisionRequested(Instant now)
    {
        Require(Status is ContractStatus.SUBMITTED or ContractStatus.UNDER_REVIEW, "request revision");
        Status = ContractStatus.REVISION_REQUESTED;
        UpdatedAt = now;
    }

    internal void BeginSigning(Instant now) { Require(Status == ContractStatus.APPROVED && RequiresESign, "start signing"); SigningState = SigningState.IN_PROGRESS; UpdatedAt = now; }
    internal void FailSigning(Instant now) { Require(Status == ContractStatus.APPROVED, "fail signing"); SigningState = SigningState.FAILED; UpdatedAt = now; }
    internal void MarkSigned(Instant now)
    {
        Require(Status is ContractStatus.APPROVED or ContractStatus.ACTIVE, "record signing");
        SigningState = SigningState.SIGNED;
        SignedAt ??= now;
        UpdatedAt = now;
    }

    public bool CanActivate(LocalDate today) => Status == ContractStatus.APPROVED && EffectiveFrom <= today && today <= EffectiveTo && (!RequiresESign || SigningState == SigningState.SIGNED);
    public void Activate(LocalDate today, Instant now)
    {
        Require(CanActivate(today), "take effect");
        Status = ContractStatus.ACTIVE;
        ActivatedAt = now;
        UpdatedAt = now;
    }

    public bool CanExpire(LocalDate today) => Status == ContractStatus.ACTIVE && EffectiveTo < today;
    public void Expire(LocalDate today, Instant now)
    {
        Require(CanExpire(today), "expire");
        Status = ContractStatus.EXPIRED;
        UpdatedAt = now;
    }

    public void Cancel(string? reason, Guid actor, Instant now)
    {
        Require(Status is ContractStatus.DRAFT or ContractStatus.SUBMITTED or ContractStatus.UNDER_REVIEW or ContractStatus.REVISION_REQUESTED or ContractStatus.APPROVED or ContractStatus.ACTIVE, "cancel");
        var note = reason?.Trim() ?? "";
        if (note.Length == 0 || Status is ContractStatus.APPROVED or ContractStatus.ACTIVE && note.Length < 10)
            throw new DomainException(ContractErrorCode.CTR_CANCEL_REASON_REQUIRED, Status == ContractStatus.ACTIVE ? "Cancelling an active contract requires a reason of at least 10 characters" : "Cancellation reason is missing");
        CancelledAt = now;
        CancelledOn = now.InZone(DateTimeZoneProviders.Tzdb["Asia/Ho_Chi_Minh"]).Date;
        Status = ContractStatus.CANCELLED;
        CancelReason = note;
        Touch(actor, now);
    }

    public void EnsureDeletable()
    {
        if (Status != ContractStatus.DRAFT || Revision > 0)
            throw new DomainException(ContractErrorCode.CTR_DELETE_NOT_ALLOWED);
    }

    public Contract CloneAsNewDraft(Guid id, string number, Guid department, Guid actor, Instant now)
    {
        if (Status is not (ContractStatus.REJECTED or ContractStatus.EXPIRED or ContractStatus.CANCELLED))
            throw new DomainException(ContractErrorCode.CTR_CLONE_NOT_ALLOWED, "Only rejected, expired or cancelled contracts can be cloned");
        var copy = CreateDraft(id, number, ToDraft(), department, RequiresESign, actor, now);
        copy.SupersedesContractId = Id;
        return copy;
    }

    public void PatchTitle(string title, Guid actor, Instant now)
    {
        Require(Status is ContractStatus.APPROVED or ContractStatus.ACTIVE, "edit minor info");
        if (string.IsNullOrWhiteSpace(title) || title.Length > 255)
            throw new DomainException(SysErrorCode.SYS_VALIDATION, "Title must be 1..255 characters");
        Title = title.Trim();
        Touch(actor, now);
    }

    public void EnsureCanAddAddendum(AddendumType type, LocalDate from, LocalDate today, ExtensionPolicy policy)
    {
        if (type == AddendumType.EXTENSION)
        {
            if (Status is not (ContractStatus.ACTIVE or ContractStatus.EXPIRED))
                throw new DomainException(AddendumErrorCode.ADD_CONTRACT_NOT_ELIGIBLE, "Only a previously active contract can be extended");
            var eligible = EffectiveTo >= today
                ? Period.DaysBetween(today, EffectiveTo) <= policy.MaxDaysBeforeExpiry
                : Period.DaysBetween(EffectiveTo, today) <= policy.MaxDaysAfterExpiry;
            if (!eligible)
                throw new DomainException(AddendumErrorCode.ADD_EXTENSION_WINDOW, $"Can only extend when ≤ {policy.MaxDaysBeforeExpiry} days remain or it expired ≤ {policy.MaxDaysAfterExpiry} days ago (expired {EffectiveTo})");
            return;
        }

        if (Status is not (ContractStatus.APPROVED or ContractStatus.ACTIVE))
            throw new DomainException(AddendumErrorCode.ADD_CONTRACT_NOT_ELIGIBLE, "Addenda can only be created for approved or active contracts");
        if (from < EffectiveFrom || from > EffectiveTo)
            throw new DomainException(AddendumErrorCode.ADD_EFFECTIVE_OUT_OF_CONTRACT, $"Addendum effective date must be within {EffectiveFrom} – {EffectiveTo}");
    }

    public bool ApplyExtension(LocalDate end, LocalDate today, Instant now)
    {
        Require(Status is ContractStatus.APPROVED or ContractStatus.ACTIVE or ContractStatus.EXPIRED, "extend");
        if (end <= EffectiveTo)
            throw new DomainException(AddendumErrorCode.ADD_INVALID_CHANGES, $"New end date must be after {EffectiveTo}");
        EffectiveTo = end;
        UpdatedAt = now;
        if (Status != ContractStatus.EXPIRED || today < EffectiveFrom || today > EffectiveTo || (RequiresESign && SigningState != SigningState.SIGNED))
            return false;
        Status = ContractStatus.ACTIVE;
        ActivatedAt = now;
        return true;
    }

    public void ApplyPaymentTerms(PaymentTerms terms, Instant now)
    {
        Require(Status is ContractStatus.APPROVED or ContractStatus.ACTIVE or ContractStatus.EXPIRED, "change payment terms");
        PaymentDays = terms.PaymentDays;
        PaymentMethod = terms.Method;
        PaymentNote = terms.Note;
        UpdatedAt = now;
    }

    public void AddServices(IReadOnlyList<ServiceRequest> added, LocalDate from, Guid addendumId, Instant now)
    {
        Require(Status is ContractStatus.APPROVED or ContractStatus.ACTIVE or ContractStatus.EXPIRED, "add service");
        foreach (var s in added)
        {
            if (HasService(s.ServiceCode))
                throw new DomainException(AddendumErrorCode.ADD_INVALID_CHANGES, $"Service {s.ServiceCode} is already in the contract");
            _services.Add(new(s.ServiceCode, s.Mandatory, from, addendumId));
        }

        UpdatedAt = now;
    }

    public bool HasService(string code) => _services.Any(s => s.ServiceCode == code);
    public Dictionary<string, object?> ContextVars() => new()
    {
        ["amount"] = Value,
        ["currency"] = Currency
    };
    public Dictionary<string, object?> Snapshot(IReadOnlyList<string> files) => new()
    {
        ["title"] = Title,
        ["requiresESign"] = RequiresESign,
        ["customerId"] = CustomerId,
        ["effectiveFrom"] = EffectiveFrom,
        ["effectiveTo"] = EffectiveTo,
        ["value"] = Value,
        ["currency"] = Currency,
        ["paymentTerms"] = new
        {
            paymentDays = PaymentDays,
            method = PaymentMethod,
            note = PaymentNote ?? ""
        },
        ["serviceTerms"] = ServiceTerms ?? "",
        ["services"] = Services.Select(s => new { serviceCode = s.ServiceCode, mandatory = s.Mandatory }).ToList(),
        ["attachments"] = files.ToArray()
    };
    internal void PrepareServicesReload() => _services.Clear();
    internal Contract DocumentProjection(ContractDraft draft, IEnumerable<ContractServiceLine> services)
    {
        var copy = CreateDraft(Id, Number, draft, OwnerDepartmentId, RequiresESign, CreatedBy, UpdatedAt);
        copy._services.Clear(); copy._services.AddRange(services); return copy;
    }
    public ContractDraft ToDraft() => new(CustomerId, Title, EffectiveFrom, EffectiveTo, Value, Currency, PaymentTerms, ServiceTerms, Services.Select(s => new ServiceRequest(s.ServiceCode, s.Mandatory)).ToList());
    private void Apply(ContractDraft d, Guid actor, Instant now)
    {
        d = d with
        {
            Currency = (d.Currency ?? "VND").Trim().ToUpperInvariant(),
            Services = d.Services ?? []
        };
        d.Validate();
        CustomerId = d.CustomerId;
        Title = d.Title.Trim();
        EffectiveFrom = d.EffectiveFrom;
        EffectiveTo = d.EffectiveTo;
        Value = d.Value;
        Currency = d.Currency;
        PaymentDays = d.PaymentTerms.PaymentDays;
        PaymentMethod = d.PaymentTerms.Method;
        PaymentNote = d.PaymentTerms.Note;
        ServiceTerms = d.ServiceTerms;
        _services.RemoveAll(s => !d.Services.Any(r => r.ServiceCode == s.ServiceCode));
        foreach (var s in d.Services)
        {
            var line = _services.FirstOrDefault(x => x.ServiceCode == s.ServiceCode);
            if (line is null)
                _services.Add(new(s.ServiceCode, s.Mandatory, null, null));
            else
                line.ChangeMandatory(s.Mandatory);
        }

        Touch(actor, now);
    }

    private void Require(bool ok, string action)
    {
        if (!ok)
            throw new DomainException(ContractErrorCode.CTR_INVALID_STATE, $"Cannot {action} contract in status {Status}");
    }

    private void Touch(Guid actor, Instant now)
    {
        UpdatedAt = now;
        UpdatedBy = actor;
    }
}