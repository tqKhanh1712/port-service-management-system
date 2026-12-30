using System.Text;
using PortFlow.Shared.Domain;
using PortFlow.Volume;

namespace PortFlow.Tests.Volume;

public class VolumeImportParsingTests
{
    [Fact]
    public void VolumeImportBatch_InitialState_CorrectStatus()
    {
        var periodId = Guid.NewGuid();
        var batchId = Guid.NewGuid();

        // 0 errors -> VALIDATED
        var batchValidated = new VolumeImportBatch(batchId, periodId, "test.csv", "sha256-hash", Guid.NewGuid(),
            10, 0, "[]", "[]");
        Assert.Equal(VolumeImportStatus.VALIDATED, batchValidated.Status);
        Assert.Equal(10, batchValidated.TotalRows);
        Assert.Equal(0, batchValidated.ErrorRows);
        Assert.Null(batchValidated.CommittedAt);

        // Commit changes status to COMMITTED
        var now = DateTimeOffset.UtcNow;
        batchValidated.Commit(now);
        Assert.Equal(VolumeImportStatus.COMMITTED, batchValidated.Status);
        Assert.Equal(now, batchValidated.CommittedAt);
        Assert.Null(batchValidated.StagedRows);

        // Cannot commit again or discard
        Assert.Throws<DomainException>(() => batchValidated.Commit(now));
        Assert.Throws<DomainException>(() => batchValidated.Discard());

        // > 0 errors -> FAILED
        var batchFailed = new VolumeImportBatch(Guid.NewGuid(), periodId, "test_err.csv", "sha256-hash-2", Guid.NewGuid(),
            10, 2, "[{\"row\":2}]", null);
        Assert.Equal(VolumeImportStatus.FAILED, batchFailed.Status);
        Assert.Throws<DomainException>(() => batchFailed.Commit(now));

        // Can discard failed batch
        batchFailed.Discard();
        Assert.Equal(VolumeImportStatus.DISCARDED, batchFailed.Status);
    }

    [Fact]
    public void PeriodLockHistory_ConstructsProperly()
    {
        var periodId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var refId = Guid.NewGuid();

        var history = new PeriodLockHistory(periodId, "LOCK", 1, actorId, "Khóa kỳ tháng 11", refId);

        Assert.Equal(periodId, history.PeriodId);
        Assert.Equal("LOCK", history.Action);
        Assert.Equal(1, history.LockSeq);
        Assert.Equal(actorId, history.ActorId);
        Assert.Equal("Khóa kỳ tháng 11", history.Reason);
        Assert.Equal(refId, history.ReferenceId);
        Assert.True(history.At <= DateTimeOffset.UtcNow);
    }
}
