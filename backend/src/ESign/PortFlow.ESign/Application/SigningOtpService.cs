using System.Net;
using System.Security.Cryptography;
using System.Text;
using Dapper;
using Microsoft.Extensions.Options;
using NodaTime;
using PortFlow.ESign.Infrastructure;
using PortFlow.Shared.Audit;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Id;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Security;

namespace PortFlow.ESign.Application;

public sealed record SmsMessage(
    string PhoneNumber,
    string RecipientName,
    string Body,
    string? DocumentType = null,
    Guid? DocumentId = null);

/// <summary>Cổng gửi SMS chuẩn — môi trường Dev/Demo dùng SimulatorSmsSender, lên thực tế thay bằng Viettel/VNPT/eSMS.</summary>
public interface ISmsSender
{
    Task SendAsync(SmsMessage message, CancellationToken ct = default);
}

public sealed class SimulatorSmsSender(DbSession session) : ISmsSender
{
    public async Task SendAsync(SmsMessage message, CancellationToken ct = default)
    {
        var conn = await session.OpenAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO esign.sms_simulator_message (id, phone_number, recipient_name, sender, body, document_type, document_id, created_at)
            VALUES (@id, @phone, @recipient, 'PortFlow', @body, @docType, @docId, now())
            """, new
        {
            id = UuidV7.Next(),
            phone = message.PhoneNumber,
            recipient = message.RecipientName,
            body = message.Body,
            docType = message.DocumentType,
            docId = message.DocumentId
        }, session.Transaction, cancellationToken: ct));
    }
}

public sealed record OtpChallengeResponse(
    Guid ChallengeId,
    string MaskedPhone,
    Instant ExpiresAt,
    int TtlSeconds,
    int MaxAttempts);

public sealed record OtpVerifyResponse(
    Guid ChallengeId,
    bool Verified,
    Instant VerifiedAt);

public sealed class SmsSimulatorItem
{
    public Guid Id { get; set; }
    public string PhoneNumber { get; set; } = "";
    public string RecipientName { get; set; } = "";
    public string Sender { get; set; } = "PortFlow";
    public string Body { get; set; } = "";
    public string? DocumentType { get; set; }
    public Guid? DocumentId { get; set; }
    public Instant CreatedAt { get; set; }
}

public sealed class SmsDirectoryEntry
{
    public string Username { get; set; } = "";
    public string FullName { get; set; } = "";
    public string PhoneNumber { get; set; } = "";
}

public sealed record SmsSimulatorInboxResponse(
    IReadOnlyList<SmsSimulatorItem> Messages,
    IReadOnlyList<SmsDirectoryEntry> Directory);

public sealed class SigningOtpService(
    DbSession session,
    ITransactionRunner tx,
    ICurrentUserProvider users,
    ISmsSender smsSender,
    IAuditAppender audit,
    IOptions<SigningOptions> options) : ISigningOtpGuard
{
    private const int TtlSeconds = 120;
    private const int MaxAttempts = 5;
    private static readonly Duration VerifiedGraceWindow = Duration.FromMinutes(5);

    private static DomainException OtpError(string code, string message, HttpStatusCode status = HttpStatusCode.UnprocessableEntity) =>
        new(new ErrorCode(code, status, message), message);

    public Task<OtpChallengeResponse> RequestAsync(
        string documentType,
        Guid documentId,
        string? documentNumber,
        CancellationToken ct = default) =>
        tx.ExecuteAsync(async token =>
        {
            if (string.IsNullOrWhiteSpace(documentType) || documentId == Guid.Empty)
                throw OtpError("OTP_INVALID_DOCUMENT", "Thiếu thông tin hồ sơ cần ký.");

            var actor = users.Current();
            var conn = await session.OpenAsync(token);
            var userInfo = await conn.QuerySingleOrDefaultAsync<(string FullName, string? Phone)>(
                new CommandDefinition("""
                    SELECT full_name AS FullName, phone_number AS Phone
                    FROM identity.app_user WHERE id = @id
                    """, new { id = actor.Id }, session.Transaction, cancellationToken: token));

            var fullName = string.IsNullOrWhiteSpace(userInfo.FullName) ? actor.FullName : userInfo.FullName;
            var phone = string.IsNullOrWhiteSpace(userInfo.Phone) ? "0909000000" : userInfo.Phone.Trim();

            var challengeId = UuidV7.Next();
            var otpCode = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
            var codeHash = HashCode(challengeId, otpCode);
            var now = SystemClock.Instance.GetCurrentInstant();
            var expiresAt = now + Duration.FromSeconds(TtlSeconds);
            var normalizedType = documentType.Trim().ToUpperInvariant();

            await conn.ExecuteAsync(new CommandDefinition("""
                INSERT INTO esign.signing_otp_challenge
                  (id, user_id, phone_number, document_type, document_id, code_hash, attempts, max_attempts, expires_at, created_at)
                VALUES (@challengeId, @userId, @phone, @normalizedType, @documentId, @codeHash, 0, @maxAttempts, @expiresAt, @now)
                """, new
            {
                challengeId,
                userId = actor.Id,
                phone,
                normalizedType,
                documentId,
                codeHash,
                maxAttempts = MaxAttempts,
                expiresAt,
                now
            }, session.Transaction, cancellationToken: token));

            var docLabel = string.IsNullOrWhiteSpace(documentNumber) ? $"{normalizedType} ({documentId.ToString()[..8]})" : documentNumber.Trim();
            var body = $"[PortFlow] Ma OTP xac thuc ky ho so {docLabel} la: {otpCode}. Hieu luc 120 giay. Tuyet doi khong chia se ma nay cho nguoi khac.";
            await smsSender.SendAsync(new SmsMessage(phone, fullName, body, normalizedType, documentId), token);

            await audit.AppendAsync(new(AuditKind.BUSINESS, actor.Id, fullName, "SIGNING_OTP", challengeId,
                normalizedType, documentId, "SIGNING_OTP_REQUESTED",
                Note: $"Đã gửi mã OTP xác thực ký tới SĐT {MaskPhone(phone)}"), token);

            return new OtpChallengeResponse(challengeId, MaskPhone(phone), expiresAt, TtlSeconds, MaxAttempts);
        }, ct);

    public async Task<OtpVerifyResponse> VerifyAsync(Guid challengeId, string? code, CancellationToken ct = default)
    {
        var trimmed = (code ?? "").Trim();
        if (trimmed.Length != 6 || !trimmed.All(char.IsAsciiDigit))
            throw OtpError("OTP_FORMAT_INVALID", "Mã OTP phải gồm đúng 6 chữ số.");

        var actor = users.Current();
        var mismatchError = (DomainException?)null;
        OtpVerifyResponse? verifiedResult = null;

        await tx.ExecuteAsync(async token =>
        {
            var conn = await session.OpenAsync(token);
            var row = await conn.QuerySingleOrDefaultAsync<ChallengeRow>(new CommandDefinition("""
                SELECT id AS Id, user_id AS UserId, phone_number AS PhoneNumber,
                       document_type AS DocumentType, document_id AS DocumentId,
                       code_hash AS CodeHash, attempts AS Attempts, max_attempts AS MaxAttempts,
                       expires_at AS ExpiresAt, verified_at AS VerifiedAt, used_at AS UsedAt
                FROM esign.signing_otp_challenge
                WHERE id = @challengeId
                FOR UPDATE
                """, new { challengeId }, session.Transaction, cancellationToken: token));

            if (row is null || row.UserId != actor.Id)
                throw OtpError("OTP_NOT_FOUND", "Không tìm thấy phiên xác thực OTP hợp lệ.", HttpStatusCode.NotFound);
            if (row.UsedAt is not null)
                throw OtpError("OTP_ALREADY_USED", "Mã OTP này đã được sử dụng. Vui lòng yêu cầu mã mới.");
            if (SystemClock.Instance.GetCurrentInstant() > row.ExpiresAt)
                throw OtpError("OTP_EXPIRED", "Mã OTP đã hết hạn (quá 120 giây). Vui lòng bấm Gửi lại mã.");
            if (row.Attempts >= row.MaxAttempts)
                throw OtpError("OTP_LOCKED", "Bạn đã nhập sai quá số lần cho phép. Vui lòng yêu cầu mã OTP mới.");

            var suppliedHash = Encoding.UTF8.GetBytes(HashCode(row.Id, trimmed));
            var storedHash = Encoding.UTF8.GetBytes(row.CodeHash);
            var matched = suppliedHash.Length == storedHash.Length &&
                          CryptographicOperations.FixedTimeEquals(suppliedHash, storedHash);

            if (!matched)
            {
                var nextAttempts = row.Attempts + 1;
                await conn.ExecuteAsync(new CommandDefinition(
                    "UPDATE esign.signing_otp_challenge SET attempts = @nextAttempts WHERE id = @id",
                    new { id = row.Id, nextAttempts }, session.Transaction, cancellationToken: token));
                var remaining = Math.Max(0, row.MaxAttempts - nextAttempts);
                mismatchError = remaining == 0
                    ? OtpError("OTP_LOCKED", "Bạn đã nhập sai quá 5 lần. Mã OTP đã bị khóa, vui lòng yêu cầu mã mới.")
                    : OtpError("OTP_INVALID", $"Mã OTP không chính xác. Còn {remaining} lần thử.");
                return; // Commit failed attempt counter before throwing outside transaction!
            }

            var verifiedAt = SystemClock.Instance.GetCurrentInstant();
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE esign.signing_otp_challenge SET verified_at = @verifiedAt WHERE id = @id",
                new { id = row.Id, verifiedAt }, session.Transaction, cancellationToken: token));

            await audit.AppendAsync(new(AuditKind.BUSINESS, actor.Id, actor.FullName, "SIGNING_OTP", row.Id,
                row.DocumentType, row.DocumentId, "SIGNING_OTP_VERIFIED",
                Note: $"Xác thực OTP thành công qua SĐT {MaskPhone(row.PhoneNumber)}"), token);

            verifiedResult = new OtpVerifyResponse(row.Id, true, verifiedAt);
        }, ct);

        if (mismatchError is not null) throw mismatchError;
        return verifiedResult!;
    }

    public Task RequireVerifiedAsync(Guid? challengeId, string documentType, Guid documentId, CancellationToken ct = default) =>
        tx.ExecuteAsync(async token =>
        {
            var actor = users.Current();
            if (actor.IsSystem) return;
            if (challengeId is null)
            {
                if (!options.Value.RequireOtp) return;
                throw OtpError("OTP_REQUIRED", "Vui lòng xác thực mã OTP gửi về số điện thoại trước khi ký.");
            }

            var conn = await session.OpenAsync(token);
            var row = await conn.QuerySingleOrDefaultAsync<ChallengeRow>(new CommandDefinition("""
                SELECT id AS Id, user_id AS UserId, phone_number AS PhoneNumber,
                       document_type AS DocumentType, document_id AS DocumentId,
                       code_hash AS CodeHash, attempts AS Attempts, max_attempts AS MaxAttempts,
                       expires_at AS ExpiresAt, verified_at AS VerifiedAt, used_at AS UsedAt
                FROM esign.signing_otp_challenge
                WHERE id = @challengeId
                FOR UPDATE
                """, new { challengeId = challengeId.Value }, session.Transaction, cancellationToken: token));

            var normalizedType = documentType.Trim().ToUpperInvariant();
            if (row is null || row.UserId != actor.Id ||
                !string.Equals(row.DocumentType, normalizedType, StringComparison.OrdinalIgnoreCase) ||
                row.DocumentId != documentId)
                throw OtpError("OTP_INVALID", "Phiên xác thực OTP không khớp với người ký hoặc hồ sơ hiện tại.");

            if (row.VerifiedAt is null)
                throw OtpError("OTP_NOT_VERIFIED", "Mã OTP chưa được xác nhận.");

            if (row.UsedAt is not null)
                throw OtpError("OTP_ALREADY_USED", "Mã OTP này đã được sử dụng. Vui lòng xác thực mã mới.");

            if (SystemClock.Instance.GetCurrentInstant() > row.VerifiedAt.Value + VerifiedGraceWindow)
                throw OtpError("OTP_EXPIRED", "Phiên xác thực OTP đã hết hiệu lực. Vui lòng lấy mã mới.");

            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE esign.signing_otp_challenge SET used_at = now() WHERE id = @id",
                new { id = row.Id }, session.Transaction, cancellationToken: token));
        }, ct);

    public async Task<SmsSimulatorInboxResponse> ListSimulatorInboxAsync(string? phone, int limit, CancellationToken ct = default)
    {
        var take = Math.Clamp(limit, 1, 100);
        var conn = await session.OpenAsync(ct);
        var sql = string.IsNullOrWhiteSpace(phone)
            ? """
              SELECT id AS Id, phone_number AS PhoneNumber, recipient_name AS RecipientName,
                     sender AS Sender, body AS Body, document_type AS DocumentType,
                     document_id AS DocumentId, created_at AS CreatedAt
              FROM esign.sms_simulator_message
              ORDER BY created_at DESC LIMIT @take
              """
            : """
              SELECT id AS Id, phone_number AS PhoneNumber, recipient_name AS RecipientName,
                     sender AS Sender, body AS Body, document_type AS DocumentType,
                     document_id AS DocumentId, created_at AS CreatedAt
              FROM esign.sms_simulator_message
              WHERE phone_number = @phone
              ORDER BY created_at DESC LIMIT @take
              """;
        var messages = (await conn.QueryAsync<SmsSimulatorItem>(new CommandDefinition(
            sql, new { phone = phone?.Trim(), take }, session.Transaction, cancellationToken: ct))).ToList();

        var directory = (await conn.QueryAsync<SmsDirectoryEntry>(new CommandDefinition("""
            SELECT username AS Username, full_name AS FullName, phone_number AS PhoneNumber
            FROM identity.app_user
            WHERE active = true AND phone_number IS NOT NULL AND phone_number <> ''
            ORDER BY phone_number ASC
            """, transaction: session.Transaction, cancellationToken: ct))).ToList();

        return new SmsSimulatorInboxResponse(messages, directory);
    }

    private static string HashCode(Guid challengeId, string code) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{challengeId:N}:{code}")));

    private static string MaskPhone(string phone)
    {
        var clean = phone.Trim();
        if (clean.Length <= 6) return "***" + clean[^Math.Min(3, clean.Length)..];
        return clean[..3] + new string('*', clean.Length - 6) + clean[^3..];
    }

    private sealed class ChallengeRow
    {
        public Guid Id { get; set; }
        public Guid UserId { get; set; }
        public string PhoneNumber { get; set; } = "";
        public string DocumentType { get; set; } = "";
        public Guid DocumentId { get; set; }
        public string CodeHash { get; set; } = "";
        public int Attempts { get; set; }
        public int MaxAttempts { get; set; }
        public Instant ExpiresAt { get; set; }
        public Instant? VerifiedAt { get; set; }
        public Instant? UsedAt { get; set; }
    }
}
