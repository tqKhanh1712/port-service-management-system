using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PortFlow.ESign;
using PortFlow.Shared.Security;
using PortFlow.Tests.Support;
using PortFlow.Tests.Support.Security;

namespace PortFlow.Tests.ESign;

public sealed class SigningOtpFixture : IntegrationFixture
{
    protected override Dictionary<string, string?> Settings()
    {
        var settings = base.Settings();
        settings["Portflow:ESign:Enabled"] = "true";
        settings["Portflow:ESign:Provider"] = "simulator";
        settings["Portflow:ESign:RequireOtp"] = "true";
        settings["Portflow:ESign:BaseUrl"] = "http://127.0.0.1:9";
        settings["Portflow:ESign:DocumentTypes:0"] = "CONTRACT";
        settings["Portflow:ESign:DocumentTypes:1"] = "ADDENDUM";
        settings["Portflow:ESign:DocumentTypes:2"] = "PAYMENT_SHEET";
        return settings;
    }

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateBuilder();
        builder.Configuration.AddInMemoryCollection(Settings());
        builder.Services.Clear();
        foreach (var existing in services) builder.Services.Add(existing);
        var initial = builder.Services.Count;
        builder.AddPortFlowESign();
        foreach (var descriptor in builder.Services.Skip(initial)) services.Add(descriptor);
    }
}

[CollectionDefinition("signing-otp-integration")]
public sealed class SigningOtpCollection : ICollectionFixture<SigningOtpFixture>;

[Collection("signing-otp-integration")]
public sealed class SigningOtpIT(SigningOtpFixture fixture) : IntegrationTest(fixture)
{
    private static readonly Regex OtpRegex = new(@"\b(\d{6})\b", RegexOptions.Compiled);

    [Fact]
    public async Task OtpFlow_HandlesRequest_WrongCode_Expiry_Verify_Consume_AndBlocksReplay()
    {
        var periodId = Guid.NewGuid();
        var contractId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        await ExecuteAsync("""
            INSERT INTO volume.volume_period (id, contract_id, customer_id, period_from, period_to, status, lock_seq, reopen_count, locked_at, locked_by, created_by)
            VALUES (@periodId, @contractId, @customerId, '2026-12-01', '2026-12-31', 'LOCKED', 1, 0, now(), @actor, @actor)
            """, new { periodId, contractId, customerId, actor = SeedUser.OPSLEAD.Id });

        // 1. Request OTP for OPSLEAD signing the volume period
        using var reqMsg = Json(HttpMethod.Post, "/api/v1/signing-otp/request", new
        {
            documentType = "VOLUME_PERIOD",
            documentId = periodId,
            documentNumber = "KY-TEST-OTP"
        });
        using var reqResp = await ClientAs(SeedUser.OPSLEAD).SendAsync(reqMsg);
        Assert.Equal(HttpStatusCode.OK, reqResp.StatusCode);
        var reqJson = await ReadJsonAsync(reqResp);
        var challengeId = reqJson.GetProperty("challengeId").GetGuid();
        Assert.False(string.IsNullOrWhiteSpace(reqJson.GetProperty("maskedPhone").GetString()));
        Assert.Equal(120, reqJson.GetProperty("ttlSeconds").GetInt32());

        // 2. Simulator SMS inbox delivers the 6-digit OTP
        var otpCode = await ReadOtpFromSimulatorInboxAsync(periodId);
        Assert.Equal(6, otpCode.Length);

        // 3. Wrong OTP fails with OTP_INVALID and increments attempts in DB
        var wrongCode = otpCode == "000000" ? "111111" : "000000";
        using var wrongResp = await ClientAs(SeedUser.OPSLEAD).SendAsync(
            Json(HttpMethod.Post, "/api/v1/signing-otp/verify", new { challengeId, code = wrongCode }));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrongResp.StatusCode);
        var wrongJson = await ReadJsonAsync(wrongResp);
        Assert.Equal("OTP_INVALID", wrongJson.GetProperty("errorCode").GetString());
        Assert.Equal(1, await ScalarAsync<int>("SELECT attempts FROM esign.signing_otp_challenge WHERE id=@challengeId", new { challengeId }));

        // 4. Expired OTP fails with OTP_EXPIRED
        using var expReqResp = await ClientAs(SeedUser.OPSLEAD).SendAsync(
            Json(HttpMethod.Post, "/api/v1/signing-otp/request", new
            {
                documentType = "VOLUME_PERIOD",
                documentId = periodId,
                documentNumber = "KY-TEST-EXPIRED"
            }));
        Assert.Equal(HttpStatusCode.OK, expReqResp.StatusCode);
        var expiredChallengeId = (await ReadJsonAsync(expReqResp)).GetProperty("challengeId").GetGuid();
        await ExecuteAsync("UPDATE esign.signing_otp_challenge SET expires_at = now() - interval '5 seconds' WHERE id=@expiredChallengeId",
            new { expiredChallengeId });
        using var expVerifyResp = await ClientAs(SeedUser.OPSLEAD).SendAsync(
            Json(HttpMethod.Post, "/api/v1/signing-otp/verify", new { challengeId = expiredChallengeId, code = "123456" }));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, expVerifyResp.StatusCode);
        Assert.Equal("OTP_EXPIRED", (await ReadJsonAsync(expVerifyResp)).GetProperty("errorCode").GetString());

        // 5. Correct OTP verifies cleanly
        using var verifyResp = await ClientAs(SeedUser.OPSLEAD).SendAsync(
            Json(HttpMethod.Post, "/api/v1/signing-otp/verify", new { challengeId, code = otpCode }));
        Assert.Equal(HttpStatusCode.OK, verifyResp.StatusCode);
        var verifyJson = await ReadJsonAsync(verifyResp);
        Assert.True(verifyJson.GetProperty("verified").GetBoolean());

        // 6. Signing with verified OTP header succeeds, writes SIGN lock history, and consumes the challenge
        using var signReq = Json(HttpMethod.Post, $"/api/v1/volume-periods/{periodId}/sign",
            new { note = "Xác nhận OTP test" }, Guid.NewGuid().ToString());
        signReq.Headers.Add(ISigningOtpGuard.HeaderName, challengeId.ToString());
        using var signResp = await ClientAs(SeedUser.OPSLEAD).SendAsync(signReq);
        Assert.Equal(HttpStatusCode.OK, signResp.StatusCode);
        var usedAtCount = await CountAsync("SELECT count(*) FROM esign.signing_otp_challenge WHERE id=@challengeId AND used_at IS NOT NULL",
            new { challengeId });
        Assert.Equal(1, usedAtCount);
        var signHistoryCount = await CountAsync("SELECT count(*) FROM volume.period_lock_history WHERE period_id=@periodId AND action='SIGN'",
            new { periodId });
        Assert.Equal(1, signHistoryCount);

        // 7. Replaying the already-consumed OTP challenge fails closed with OTP_ALREADY_USED
        using var replayReq = Json(HttpMethod.Post, $"/api/v1/volume-periods/{periodId}/sign",
            new { note = "Replay attempt" }, Guid.NewGuid().ToString());
        replayReq.Headers.Add(ISigningOtpGuard.HeaderName, challengeId.ToString());
        using var replayResp = await ClientAs(SeedUser.OPSLEAD).SendAsync(replayReq);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, replayResp.StatusCode);
        Assert.Equal("OTP_ALREADY_USED", (await ReadJsonAsync(replayResp)).GetProperty("errorCode").GetString());
    }

    private async Task<string> ReadOtpFromSimulatorInboxAsync(Guid documentId)
    {
        using var resp = await Anonymous.GetAsync("/api/v1/signing-otp/simulator-inbox?limit=20");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var inbox = await ReadJsonAsync(resp);
        foreach (var item in inbox.GetProperty("messages").EnumerateArray())
        {
            if (item.TryGetProperty("documentId", out var docProp) &&
                docProp.ValueKind == JsonValueKind.String &&
                docProp.GetGuid() == documentId)
            {
                var match = OtpRegex.Match(item.GetProperty("body").GetString() ?? "");
                if (match.Success) return match.Groups[1].Value;
            }
        }
        throw new InvalidOperationException($"No OTP SMS found in simulator inbox for document {documentId}");
    }

    private static HttpRequestMessage Json(HttpMethod method, string url, object body, string? idempotencyKey = null)
    {
        var req = new HttpRequestMessage(method, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
        };
        if (idempotencyKey is not null) req.Headers.Add("Idempotency-Key", idempotencyKey);
        return req;
    }
}
