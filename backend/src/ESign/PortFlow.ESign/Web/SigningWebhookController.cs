using System.Text;
using System.Text.Json;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

using PortFlow.ESign.Domain;
using PortFlow.ESign.Infrastructure;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Time;

namespace PortFlow.ESign.Web;

[ApiController, Route("api/v1/webhooks/esign"), AllowAnonymous]
public sealed class SigningWebhookController(IOptions<SigningOptions> options, IBusinessClock clock,
    SigningRepository repo, ITransactionRunner tx,SigningTelemetry telemetry) : ControllerBase
{
    [HttpPost, RequestSizeLimit(65536), EnableRateLimiting("esign-webhook")]
    public async Task<IActionResult> Receive()
    {
        var ct = HttpContext.RequestAborted;
        if (Request.Headers["X-ESign-Provider"] != options.Value.Provider)
            throw SigningRules.Error("SIG_WEBHOOK_INVALID_SIGNATURE", System.Net.HttpStatusCode.Unauthorized);
        using var buffer = new MemoryStream(); var chunk = new byte[8192]; int read;
        while ((read = await Request.Body.ReadAsync(chunk, ct)) > 0) { if (buffer.Length + read > 65536) return StatusCode(413); await buffer.WriteAsync(chunk.AsMemory(0, read), ct); }
        var raw = buffer.ToArray(); WebhookSignature.Verify(options.Value.WebhookSecret, Request.Headers["X-ESign-Timestamp"].ToString(), Request.Headers["X-ESign-Signature"].ToString(), raw, clock.Now());
        ProviderEvent? update;
        try { update = JsonSerializer.Deserialize<ProviderEvent>(raw, new JsonSerializerOptions(JsonSerializerDefaults.Web)); }
        catch (JsonException) { return BadRequest(new { errorCode = "SIG_WEBHOOK_INVALID_BODY" }); }
        if (update is null || string.IsNullOrWhiteSpace(update.EventId) || update.EventId.Length > 200
            || string.IsNullOrWhiteSpace(update.EnvelopeId) || update.EnvelopeId.Length > 200) return BadRequest(new { errorCode = "SIG_WEBHOOK_INVALID_BODY" });
        _ = SigningRules.ProviderStatus(update.Status);
        var inserted=await tx.ExecuteAsync(token => repo.ExecuteAsync("""
            INSERT INTO esign.webhook_inbox(provider,provider_event_id,payload,result,received_at)
            VALUES(@provider,@EventId,CAST(@payload AS jsonb),'RECEIVED',@now) ON CONFLICT(provider,provider_event_id) DO NOTHING
            """, new { provider = options.Value.Provider, update.EventId, payload = Encoding.UTF8.GetString(raw), now = clock.Now() }, token), ct);
        telemetry.Webhooks.Add(1,new KeyValuePair<string,object?>("result",inserted==0?"duplicate":"accepted"));
        return Ok(new { result = "ACCEPTED" });
    }
}
