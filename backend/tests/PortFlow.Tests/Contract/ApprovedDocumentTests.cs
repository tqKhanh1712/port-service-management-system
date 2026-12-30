using System.Text;
using NodaTime;
using PortFlow.Contract.Infrastructure;
using PortFlow.Shared.Domain;

namespace PortFlow.Tests.Contract;

public sealed class ApprovedDocumentTests
{
    private static readonly Instant ApprovedAt = Instant.FromUtc(2026, 10, 24, 0, 0);

    [Theory]
    [InlineData("CONTRACT")]
    [InlineData("ADDENDUM")]
    public void ReadingOriginalReturnsStableHashAndDefensiveCopy(string type)
    {
        var bytes = Encoding.ASCII.GetBytes("%PDF-1.4\n%%EOF");
        var artifact = ApprovedDocument.Create(type, Guid.NewGuid(), 2, "{}", 1, "test-v1", "original.pdf", bytes, ApprovedAt);
        var first = artifact.Read();
        bytes[0] = 0;
        first.Content[0] = 0;
        var second = artifact.Read();
        Assert.Equal((byte)'%', second.Content[0]);
        Assert.Equal(artifact.Sha256, second.Sha256);
        Assert.False(second.Draft);
        Assert.Equal("application/pdf", second.ContentType);
        Assert.Equal("original.pdf", second.FileName);
    }

    [Fact]
    public void ReadRejectsContentThatDoesNotMatchStoredHash()
    {
        var artifact = ApprovedDocument.Create("CONTRACT", Guid.NewGuid(), 1, "{}", 1, "test-v1", "original.pdf", [1, 2, 3], ApprovedAt);
        artifact.PdfBytes[0] = 9; // Simulated corruption, not a supported persistence mutation.
        Assert.Equal(SysErrorCode.SYS_DATA_INTEGRITY, Assert.Throws<DomainException>(() => artifact.Read()).Code);
    }

    [Fact]
    public void EmptyPdfCannotBeFrozen() => Assert.Throws<InvalidOperationException>(() =>
        ApprovedDocument.Create("CONTRACT", Guid.NewGuid(), 1, "{}", 1, "test-v1", "original.pdf", [], ApprovedAt));
}
