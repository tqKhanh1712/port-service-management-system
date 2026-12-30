using PortFlow.Shared.Domain;
using PortFlow.Volume;

namespace PortFlow.Tests.Volume;

public class VolumeDomainTests
{
    private static readonly Guid PeriodId = Guid.Parse("0192f0c2-0000-7000-8000-000000000101");
    private static readonly Guid ContractId = Guid.Parse("0192f0c0-0000-7000-8000-000000000101");
    private static readonly Guid CustomerId = Guid.Parse("0192f0b0-0000-7000-8000-000000000001");
    private static readonly Guid ActorId = Guid.Parse("0192f0a1-0000-7000-8000-000000000001");

    [Fact]
    public void CreatePeriod_WithValidDates_InitializesCorrectly()
    {
        var from = new DateOnly(2026, 11, 1);
        var to = new DateOnly(2026, 11, 30);
        var period = new VolumePeriod(PeriodId, ContractId, CustomerId, from, to, ActorId);

        Assert.Equal(PeriodId, period.Id);
        Assert.Equal(ContractId, period.ContractId);
        Assert.Equal(CustomerId, period.CustomerId);
        Assert.Equal(from, period.PeriodFrom);
        Assert.Equal(to, period.PeriodTo);
        Assert.Equal(PeriodStatus.OPEN, period.Status);
        Assert.Equal(0, period.LockSeq);
        Assert.True(period.CanEdit);
        Assert.Equal(0, period.ReopenCount);
        Assert.Null(period.LockedAt);
        Assert.Null(period.LockedBy);
    }

    [Fact]
    public void CreatePeriod_WithFromGreaterThanTo_ThrowsDomainException()
    {
        var from = new DateOnly(2026, 11, 30);
        var to = new DateOnly(2026, 11, 1);

        var ex = Assert.Throws<DomainException>(() => new VolumePeriod(PeriodId, ContractId, CustomerId, from, to, ActorId));
        Assert.Equal(VolumeErrors.RecordInvalid.Code, ex.Code.Code);
    }

    [Fact]
    public void Lock_WhenOpenAndNoPending_Succeeds()
    {
        var period = new VolumePeriod(PeriodId, ContractId, CustomerId, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30), ActorId);
        var now = DateTimeOffset.UtcNow;

        period.Lock(ActorId, now, hasPending: false);

        Assert.Equal(PeriodStatus.LOCKED, period.Status);
        Assert.Equal(1, period.LockSeq);
        Assert.Equal(now, period.LockedAt);
        Assert.Equal(ActorId, period.LockedBy);
        Assert.False(period.CanEdit);
    }

    [Fact]
    public void Lock_WhenPendingRecordsExist_ThrowsPendingRecordsException()
    {
        var period = new VolumePeriod(PeriodId, ContractId, CustomerId, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30), ActorId);

        var ex = Assert.Throws<DomainException>(() => period.Lock(ActorId, DateTimeOffset.UtcNow, hasPending: true));
        Assert.Equal(VolumeErrors.PendingRecords.Code, ex.Code.Code);
    }

    [Fact]
    public void Lock_WhenAlreadyLocked_ThrowsInvalidTransition()
    {
        var period = new VolumePeriod(PeriodId, ContractId, CustomerId, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30), ActorId);
        period.Lock(ActorId, DateTimeOffset.UtcNow, hasPending: false);

        var ex = Assert.Throws<DomainException>(() => period.Lock(ActorId, DateTimeOffset.UtcNow, hasPending: false));
        Assert.Equal(VolumeErrors.InvalidTransition.Code, ex.Code.Code);
    }

    [Fact]
    public void Reopen_WhenLockedAndValidReason_Succeeds()
    {
        var period = new VolumePeriod(PeriodId, ContractId, CustomerId, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30), ActorId);
        period.Lock(ActorId, DateTimeOffset.UtcNow, hasPending: false);

        period.Reopen(ActorId, "Bổ sung chứng từ từ cảng", hasHold: false);

        Assert.Equal(PeriodStatus.REOPENED, period.Status);
        Assert.Equal(1, period.ReopenCount);
        Assert.Equal("Bổ sung chứng từ từ cảng", period.LastReopenReason);
        Assert.True(period.CanEdit);
    }

    [Fact]
    public void Reopen_ClearsPreviousSignature()
    {
        var period = new VolumePeriod(PeriodId, ContractId, CustomerId, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30), ActorId);
        var now = DateTimeOffset.UtcNow;
        period.Lock(ActorId, now, hasPending: false, actorName: "Trần Đình Trọng", signatureHash: "abc123hash");
        Assert.Equal("abc123hash", period.SignatureHash);
        Assert.Equal(ActorId, period.SignedBy);

        period.Reopen(ActorId, "Mở lại kỳ để điều chỉnh dữ liệu", hasHold: false);

        Assert.Null(period.SignatureHash);
        Assert.Null(period.SignedBy);
        Assert.Null(period.SignedByName);
        Assert.Null(period.SignedAt);
    }

    [Fact]
    public void Reopen_WhenNotLocked_ThrowsInvalidTransition()
    {
        var period = new VolumePeriod(PeriodId, ContractId, CustomerId, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30), ActorId);

        var ex = Assert.Throws<DomainException>(() => period.Reopen(ActorId, "Lý do mở lại trên 10 ký tự", hasHold: false));
        Assert.Equal(VolumeErrors.InvalidTransition.Code, ex.Code.Code);
    }

    [Fact]
    public void Reopen_WhenBillingHoldExists_ThrowsPeriodHeldException()
    {
        var period = new VolumePeriod(PeriodId, ContractId, CustomerId, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30), ActorId);
        period.Lock(ActorId, DateTimeOffset.UtcNow, hasPending: false);

        var ex = Assert.Throws<DomainException>(() => period.Reopen(ActorId, "Lý do mở lại hợp lệ dài", hasHold: true));
        Assert.Equal(VolumeErrors.PeriodHeld.Code, ex.Code.Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Ngắn")]
    [InlineData("Dưới 10")]
    public void Reopen_WhenReasonTooShort_ThrowsReopenReasonRequired(string shortReason)
    {
        var period = new VolumePeriod(PeriodId, ContractId, CustomerId, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30), ActorId);
        period.Lock(ActorId, DateTimeOffset.UtcNow, hasPending: false);

        var ex = Assert.Throws<DomainException>(() => period.Reopen(ActorId, shortReason, hasHold: false));
        Assert.Equal(VolumeErrors.ReopenReasonRequired.Code, ex.Code.Code);
    }

    [Fact]
    public void VolumeRecord_ValidationAndConfirm()
    {
        var recId = Guid.NewGuid();
        var record = new VolumeRecord(recId, PeriodId, "CONT20_HANDLING", new DateOnly(2026, 11, 5),
            42m, "CONT20", VolumeRecordSource.MANUAL, null, "REF-001", VolumeRecordStatus.PENDING_RECONCILE, "Ghi chú");

        Assert.Equal(recId, record.Id);
        Assert.Equal(42m, record.Quantity);
        Assert.Equal(VolumeRecordStatus.PENDING_RECONCILE, record.Status);

        record.Confirm();
        Assert.Equal(VolumeRecordStatus.CONFIRMED, record.Status);
    }

    [Theory]
    [InlineData("CONT20")]
    [InlineData("TEU")]
    [InlineData("TRIP")]
    public void VolumeRecord_FractionalQuantityForDiscreteUom_ThrowsException(string uom)
    {
        Assert.Throws<DomainException>(() => new VolumeRecord(Guid.NewGuid(), PeriodId, "CONT20_HANDLING",
            new DateOnly(2026, 11, 5), 42.125m, uom, VolumeRecordSource.MANUAL, null, null, VolumeRecordStatus.CONFIRMED, null));
    }

    [Fact]
    public void VolumeRecord_FractionalQuantityForContinuousUom_IsAccepted()
    {
        var record = new VolumeRecord(Guid.NewGuid(), PeriodId, "BULK_HANDLING",
            new DateOnly(2026, 11, 5), 42.125m, "TON", VolumeRecordSource.MANUAL, null, null, VolumeRecordStatus.CONFIRMED, null);

        Assert.Equal(42.125m, record.Quantity);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void VolumeRecord_NonPositiveQuantity_ThrowsException(decimal qty)
    {
        Assert.Throws<DomainException>(() => new VolumeRecord(Guid.NewGuid(), PeriodId, "CONT20_HANDLING",
            new DateOnly(2026, 11, 5), qty, "CONT20", VolumeRecordSource.MANUAL, null, null, VolumeRecordStatus.CONFIRMED, null));
    }

    [Fact]
    public void VolumeRecord_MoreThan3Decimals_ThrowsException()
    {
        Assert.Throws<DomainException>(() => new VolumeRecord(Guid.NewGuid(), PeriodId, "CONT20_HANDLING",
            new DateOnly(2026, 11, 5), 10.1234m, "CONT20", VolumeRecordSource.MANUAL, null, null, VolumeRecordStatus.CONFIRMED, null));
    }

    [Fact]
    public void BillingHold_Release_SetsReleasedAt()
    {
        var hold = new BillingHold(Guid.NewGuid(), PeriodId, Guid.NewGuid(), 1);
        Assert.Null(hold.ReleasedAt);

        hold.Release();
        Assert.NotNull(hold.ReleasedAt);
    }
}
