using System.Net.Http.Json;

using Microsoft.Extensions.Options;

using PortFlow.ESign.Api;
using PortFlow.ESign.Domain;

namespace PortFlow.ESign.Infrastructure;

public sealed record SignedDocument(string Url, string Sha256);
public sealed record ProviderEvent(string EventId, string EnvelopeId, string Status, DateTimeOffset OccurredAt, SignedDocument? SignedDocument, string? Reason);
public interface IESignProvider
{
    Task<string> SendAsync(SigningRow session, IReadOnlyList<SignerSpec> signers, byte[] pdf, CancellationToken ct);
    Task<ProviderEvent> StatusAsync(string envelope, CancellationToken ct);
    Task CancelAsync(string envelope, CancellationToken ct);
    Task<byte[]> DownloadAsync(SignedDocument file, CancellationToken ct);
}
public sealed class SimulatorProvider(HttpClient http, IOptions<SigningOptions> options) : IESignProvider
{
    private readonly SigningOptions o = options.Value;
    private HttpRequestMessage Request(HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, new Uri(new Uri(o.BaseUrl.TrimEnd('/') + "/"), path));
        request.Headers.Add("X-Api-Key", o.ApiKey); return request;
    }
    public async Task<string> SendAsync(SigningRow session, IReadOnlyList<SignerSpec> signers, byte[] pdf, CancellationToken ct)
    {
        using var request = Request(HttpMethod.Post, "envelopes");
        request.Headers.Add("Idempotency-Key", session.Id.ToString()); // stable across uncertain retries
        request.Content = JsonContent.Create(new { externalRef = session.Id, documentBase64 = Convert.ToBase64String(pdf), sha256 = session.FileSha256, signers, callbackUrl = o.CallbackUrl });
        using var response = await http.SendAsync(request, ct); response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<EnvelopeResponse>(ct);
        return !string.IsNullOrWhiteSpace(result?.EnvelopeId) && result.EnvelopeId.Length <= 200 ? result.EnvelopeId
            : throw SigningRules.Error("SIG_PROVIDER_RESPONSE_INVALID");
    }
    public async Task<ProviderEvent> StatusAsync(string envelope, CancellationToken ct)
    {
        using var request = Request(HttpMethod.Get, "envelopes/" + Uri.EscapeDataString(envelope));
        using var response = await http.SendAsync(request, ct); response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ProviderEvent>(ct) ?? throw SigningRules.Error("SIG_PROVIDER_RESPONSE_INVALID");
    }
    public async Task CancelAsync(string envelope, CancellationToken ct)
    {
        using var request = Request(HttpMethod.Delete, "envelopes/" + Uri.EscapeDataString(envelope));
        using var response = await http.SendAsync(request, ct); response.EnsureSuccessStatusCode();
    }
    public async Task<byte[]> DownloadAsync(SignedDocument file, CancellationToken ct)
    {
        // Never follow redirects or accept arbitrary callback URLs/hosts. Exact configured provider origin only.
        var origin = new Uri(o.BaseUrl);
        if (!Uri.TryCreate(file.Url, UriKind.Absolute, out var uri) || uri.Scheme != origin.Scheme || uri.Host != origin.Host
            || uri.Port != origin.Port || uri.UserInfo.Length > 0 || !uri.AbsolutePath.StartsWith("/envelopes/", StringComparison.Ordinal))
            throw SigningRules.Error("SIG_DOWNLOAD_URL_REJECTED");
        using var request = Request(HttpMethod.Get, uri.PathAndQuery);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct); response.EnsureSuccessStatusCode();
        await using var source = await response.Content.ReadAsStreamAsync(ct); using var target = new MemoryStream();
        var buffer = new byte[65536]; int read;
        while ((read = await source.ReadAsync(buffer, ct)) > 0) { if (target.Length + read > 26214400) throw SigningRules.Error("SIG_INVALID_PDF"); await target.WriteAsync(buffer.AsMemory(0, read), ct); }
        var bytes = target.ToArray(); SigningFileStore.ValidatePdf(bytes); return bytes;
    }
    private sealed record EnvelopeResponse(string EnvelopeId);
}