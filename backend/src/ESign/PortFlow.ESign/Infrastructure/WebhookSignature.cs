using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;

using NodaTime;

using PortFlow.ESign.Domain;

namespace PortFlow.ESign.Infrastructure;

public static class WebhookSignature
{
    public static string Sign(string secret, string timestamp, byte[] body)
    {
        var prefix = Encoding.UTF8.GetBytes(timestamp + ".");
        byte[] message = [.. prefix, .. body];
        return "v1=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), message));
    }
    public static void Verify(string secret, string timestamp, string signature, byte[] body, Instant now)
    {
        if (secret.Length < 32 || !long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            || !signature.StartsWith("v1=", StringComparison.Ordinal) || signature.Length != 67)
            throw SigningRules.Error("SIG_WEBHOOK_INVALID_SIGNATURE", HttpStatusCode.Unauthorized);
        byte[] actual;
        try { actual = Convert.FromHexString(signature[3..]); }
        catch (FormatException) { throw SigningRules.Error("SIG_WEBHOOK_INVALID_SIGNATURE", HttpStatusCode.Unauthorized); }
        var expected = Convert.FromHexString(Sign(secret, timestamp, body)[3..]);
        if (!CryptographicOperations.FixedTimeEquals(expected, actual))
            throw SigningRules.Error("SIG_WEBHOOK_INVALID_SIGNATURE", HttpStatusCode.Unauthorized);
        if (Math.Abs((decimal)now.ToUnixTimeSeconds() - seconds) > 300)
            throw SigningRules.Error("SIG_WEBHOOK_TIMESTAMP_SKEW", HttpStatusCode.BadRequest);
    }
}