namespace PortFlow.ESign.Infrastructure;

public sealed class SigningOptions
{
    public string Provider { get; set; } = "simulator";
    public bool RequireOtp { get; set; } = false;
    public string[] DocumentTypes { get; set; } = ["CONTRACT", "ADDENDUM", "PAYMENT_SHEET"];
    public string BaseUrl { get; set; } = "http://localhost:8090";
    public string ApiKey { get; set; } = "";
    public string WebhookSecret { get; set; } = "";
    public string CallbackUrl { get; set; } = "http://localhost:8080/api/v1/webhooks/esign";
    public string? StoragePublicUrl { get; set; }
    public int MaxAttempts { get; set; } = 5;
    public TimeSpan BaseDelay { get; set; } = TimeSpan.FromSeconds(10);
    public TimeSpan MaxDelay { get; set; } = TimeSpan.FromMinutes(10);
    public TimeSpan SessionTtl { get; set; } = TimeSpan.FromDays(7);
    public TimeSpan StaleAfter { get; set; } = TimeSpan.FromHours(1);
    public TimeSpan SendLease { get; set; } = TimeSpan.FromMinutes(2);
}
