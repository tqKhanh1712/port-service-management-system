using System.Security.Cryptography;
using System.Text.Json;
using NodaTime;
using PortFlow.ESign.Api;
using PortFlow.Shared.Config;

namespace PortFlow.Tests.ESign;

public sealed class SigningContractCompatibilityTests
{
    [Fact]
    public void Renderer_constructors_preserve_pdf_metadata_and_original_hash()
    {
        var bytes = "%PDF-1.7\nimmutable approved content"u8.ToArray();
        var legacy = new RenderedDocument("approved.pdf", RenderedDocument.PDF, bytes, false);
        var signing = new RenderedDocument(bytes, "approved.pdf");
        Assert.Equal(legacy, signing);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), signing.Sha256);
        Assert.True((legacy with { Draft = true }).Draft);
        Assert.Equal(legacy.Sha256, (legacy with { Draft = true }).Sha256);
    }

    [Fact]
    public void Completion_evidence_uses_applied_transition_and_ignores_duplicate_callbacks()
    {
        var signedAt = Instant.FromUtc(2026, 11, 20, 0, 0);
        var session = Session("SIGNED", [
            new(3, "WEBHOOK", "duplicate", "SIGNED", "SIGNED", false, signedAt + Duration.FromHours(1)),
            new(2, "WEBHOOK", "completed", "IN_PROGRESS", "SIGNED", true, signedAt),
            new(1, "WEBHOOK", "ignored", "IN_PROGRESS", "SIGNED", false, signedAt - Duration.FromHours(1))]);

        Assert.Equal(signedAt, session.SignedAt);
        var json = JsonSerializer.Serialize(session, JsonConfig.Options);
        Assert.Equal(signedAt, JsonSerializer.Deserialize<SigningSessionView>(json, JsonConfig.Options)!.SignedAt);
        Assert.Contains("\"signedAt\":\"2026-11-20T00:00:00Z\"", json);
    }

    [Theory]
    [InlineData("SIGNED")]
    [InlineData("FAILED")]
    [InlineData("PENDING_SEND")]
    public void Missing_completion_evidence_is_not_inferred_from_session_creation(string status)
    {
        Assert.Null(Session(status, []).SignedAt);
    }

    private static SigningSessionView Session(string status, IReadOnlyList<SigningEventView> timeline) =>
        new(Guid.NewGuid(), "CONTRACT", Guid.NewGuid(), "simulator", null, status,
            Guid.NewGuid(), new string('a', 64), null, null, 0, Instant.MinValue, null,
            Instant.MaxValue, Instant.MinValue, 0, [], timeline);
}
