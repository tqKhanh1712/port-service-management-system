namespace PortFlow.Shared.Security;

/// <summary>
/// Kiểm tra &amp; tiêu thụ mã xác thực OTP ký số (chống ký ké) trên các API thực hiện ký.
/// </summary>
public interface ISigningOtpGuard
{
    const string HeaderName = "X-Signing-Otp-Challenge";

    Task RequireVerifiedAsync(Guid? challengeId, string documentType, Guid documentId, CancellationToken ct = default);

    static Guid? ParseHeader(string? raw) =>
        Guid.TryParse(raw?.Trim(), out var id) && id != Guid.Empty ? id : null;
}

internal sealed class NoOpSigningOtpGuard : ISigningOtpGuard
{
    public Task RequireVerifiedAsync(Guid? challengeId, string documentType, Guid documentId, CancellationToken ct = default) =>
        Task.CompletedTask;
}
