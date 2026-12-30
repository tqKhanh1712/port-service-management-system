using System.Text;
using PortFlow.Audit;
using PortFlow.Shared.Domain;

namespace PortFlow.Tests.Audit;

public class AuditExportAndVerifyTests
{
    [Fact]
    public void VerifyRequest_RecordStructure()
    {
        var from = DateTimeOffset.UtcNow.AddDays(-5);
        var to = DateTimeOffset.UtcNow;
        var req = new VerifyRequest(from, to);

        Assert.Equal(from, req.From);
        Assert.Equal(to, req.To);
    }

    [Fact]
    public void VerifyResult_ValidAndInvalidStates()
    {
        var validResult = new VerifyResult(true, 50, null, null, null);
        Assert.True(validResult.Valid);
        Assert.Equal(50, validResult.CheckedCount);
        Assert.Null(validResult.FirstBrokenId);

        var brokenResult = new VerifyResult(false, 12, 12, "expected-hash-abc", "actual-hash-xyz");
        Assert.False(brokenResult.Valid);
        Assert.Equal(12, brokenResult.CheckedCount);
        Assert.Equal(12, brokenResult.FirstBrokenId);
        Assert.Equal("expected-hash-abc", brokenResult.ExpectedHash);
        Assert.Equal("actual-hash-xyz", brokenResult.ActualHash);
    }

    [Fact]
    public void AuditErrors_DefinitionsAreCorrect()
    {
        Assert.Equal("AUD_RANGE_TOO_LARGE", AuditErrors.RangeTooLarge.Code);
        Assert.Equal("AUD_RANGE_INVALID", AuditErrors.InvalidRange.Code);
        Assert.Equal("AUD_EXPORT_SCOPE_REQUIRED", AuditErrors.ExportScopeRequired.Code);
    }
}
