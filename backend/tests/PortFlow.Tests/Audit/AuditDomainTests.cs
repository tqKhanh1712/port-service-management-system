using PortFlow.Shared.Audit;
using System.Security.Cryptography;
using System.Text;
using PortFlow.Audit;

namespace PortFlow.Tests.Audit;

public class AuditDomainTests
{
    [Fact]
    public void HashChain_ComputesDeterministicHash()
    {
        var entry1 = new AuditEntry
        {
            Id = 1,
            OccurredAt = new DateTimeOffset(2026, 11, 15, 10, 0, 0, TimeSpan.Zero),
            Kind = AuditKind.BUSINESS,
            ActorId = Guid.Parse("0192f0a1-0000-7000-8000-000000000001"),
            ActorNameSnapshot = "Nguyễn Văn KT",
            EntityType = "VOLUME_PERIOD",
            EntityId = Guid.Parse("0192f0c2-0000-7000-8000-000000000101"),
            RootType = "VOLUME_PERIOD",
            RootId = Guid.Parse("0192f0c2-0000-7000-8000-000000000101"),
            Action = "PERIOD_LOCKED",
            FromStatus = "OPEN",
            ToStatus = "LOCKED",
            Note = "Khóa kỳ tháng 11",
            CorrelationId = "corr-123456",
            PrevHash = new string('0', 64),
        };

        var hash1 = HashChain.Compute(entry1);
        Assert.NotNull(hash1);
        Assert.Equal(64, hash1.Length);

        // Computing again with exact same data yields exact same hash
        var hash2 = HashChain.Compute(entry1);
        Assert.Equal(hash1, hash2);

        // Modifying any field changes the hash
        entry1.Note = "Ghi chú đã bị sửa";
        var hash3 = HashChain.Compute(entry1);
        Assert.NotEqual(hash1, hash3);
    }

    [Fact]
    public void HashChain_ChainingDetectsBreak()
    {
        var entry1 = new AuditEntry
        {
            Id = 1,
            OccurredAt = new DateTimeOffset(2026, 11, 15, 10, 0, 0, TimeSpan.Zero),
            Kind = AuditKind.BUSINESS,
            ActorNameSnapshot = "User 1",
            EntityType = "VOLUME_PERIOD",
            EntityId = Guid.NewGuid(),
            RootType = "VOLUME_PERIOD",
            RootId = Guid.NewGuid(),
            Action = "CREATED",
            PrevHash = new string('0', 64),
        };
        entry1.Hash = HashChain.Compute(entry1);

        var entry2 = new AuditEntry
        {
            Id = 2,
            OccurredAt = new DateTimeOffset(2026, 11, 15, 10, 5, 0, TimeSpan.Zero),
            Kind = AuditKind.BUSINESS,
            ActorNameSnapshot = "User 2",
            EntityType = "VOLUME_PERIOD",
            EntityId = entry1.EntityId,
            RootType = "VOLUME_PERIOD",
            RootId = entry1.RootId,
            Action = "PERIOD_LOCKED",
            PrevHash = entry1.Hash,
        };
        entry2.Hash = HashChain.Compute(entry2);

        // Chain is valid
        Assert.Equal(entry1.Hash, entry2.PrevHash);
        Assert.Equal(entry2.Hash, HashChain.Compute(entry2));

        // If entry1 is tampered with, entry2.PrevHash no longer matches entry1.Hash
        entry1.Action = "TAMPERED";
        var recomputedEntry1 = HashChain.Compute(entry1);
        Assert.NotEqual(entry2.PrevHash, recomputedEntry1);
    }

    [Fact]
    public void CanonicalJson_NormalizesPropertyOrdering()
    {
        var jsonA = "{\"b\": 2, \"a\": 1}";
        var jsonB = "{\"a\": 1, \"b\": 2}";

        var normalizedA = CanonicalJson.NormalizeStored(jsonA);
        var normalizedB = CanonicalJson.NormalizeStored(jsonB);

        Assert.Equal(normalizedA, normalizedB);
        Assert.Equal("{\"a\":1,\"b\":2}", normalizedA);
    }
}
