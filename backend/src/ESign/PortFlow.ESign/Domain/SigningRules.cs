using System.Net;

using PortFlow.Shared.Domain;

namespace PortFlow.ESign.Domain;

public static class SigningRules
{
    public static readonly string[] Active = ["PENDING_SEND", "SENDING", "PENDING_MANUAL_RETRY", "IN_PROGRESS"];
    public static readonly string[] Terminal = ["SIGNED", "FAILED", "CANCELLED", "EXPIRED"];
    public static bool IsTerminal(string status) => Terminal.Contains(status);
    public static string ProviderStatus(string status) => status switch
    {
        "SIGNED" => "SIGNED",
        "DECLINED" or "FAILED" => "FAILED",
        "CANCELLED" => "CANCELLED",
        "EXPIRED" => "EXPIRED",
        "IN_PROGRESS" => "IN_PROGRESS",
        _ => throw Error("SIG_PROVIDER_STATUS_INVALID", HttpStatusCode.BadRequest),
    };
    public static bool CanApply(string current, string next) => !IsTerminal(current)
        && current == "IN_PROGRESS" && IsTerminal(next);
    public static TimeSpan Backoff(int attempt, TimeSpan initial, TimeSpan maximum) =>
        TimeSpan.FromSeconds(Math.Min(maximum.TotalSeconds, initial.TotalSeconds * Math.Pow(2, Math.Min(30, Math.Max(0, attempt - 1)))));
    public static void RequireCancel(string status)
    {
        if (status is not ("PENDING_SEND" or "PENDING_MANUAL_RETRY" or "IN_PROGRESS")) throw Error("SIG_INVALID_TRANSITION");
    }
    public static void RequireRetry(string status)
    {
        if (status != "PENDING_MANUAL_RETRY") throw Error("SIG_INVALID_TRANSITION");
    }
    public static string Reason(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 2000)
            throw Error("SIG_REASON_REQUIRED", HttpStatusCode.UnprocessableEntity);
        return reason.Trim();
    }
    public static DomainException Error(string code, HttpStatusCode status = HttpStatusCode.Conflict) =>
        new(new ErrorCode(code, status, code));
}