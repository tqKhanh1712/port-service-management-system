using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using PortFlow.ESign.Application;
using PortFlow.ESign.Infrastructure;

namespace PortFlow.ESign.Web;

[ApiController]
[Route("api/v1/signing-otp")]
public sealed class SigningOtpController(SigningOtpService otp, IOptions<SigningOptions> options) : ControllerBase
{
    public sealed record RequestOtpBody(string DocumentType, Guid DocumentId, string? DocumentNumber = null);
    public sealed record VerifyOtpBody(Guid ChallengeId, string Code);

    [HttpPost("request"), Authorize]
    public Task<OtpChallengeResponse> RequestOtp([FromBody] RequestOtpBody body) =>
        otp.RequestAsync(body.DocumentType, body.DocumentId, body.DocumentNumber, HttpContext.RequestAborted);

    [HttpPost("verify"), Authorize]
    public Task<OtpVerifyResponse> VerifyOtp([FromBody] VerifyOtpBody body) =>
        otp.VerifyAsync(body.ChallengeId, body.Code, HttpContext.RequestAborted);

    /// <summary>
    /// Hộp thư SMS giả lập cho điện thoại / tab thứ 2 ở môi trường Dev/Demo.
    /// Chỉ mở khi Provider == "simulator".
    /// </summary>
    [HttpGet("simulator-inbox"), AllowAnonymous]
    public async Task<ActionResult<SmsSimulatorInboxResponse>> SimulatorInbox([FromQuery] string? phone = null, [FromQuery] int limit = 30)
    {
        if (!string.Equals(options.Value.Provider, "simulator", StringComparison.OrdinalIgnoreCase))
            return NotFound();
        return Ok(await otp.ListSimulatorInboxAsync(phone, limit, HttpContext.RequestAborted));
    }
}
