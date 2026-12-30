using PortFlow.ESign.Api;

namespace PortFlow.ESign.Infrastructure;

/// <summary>
/// Extension point specified by F08, intentionally not registered. Production integration must implement
/// OAuth, envelope creation using externalRef, Connect HMAC validation, status mapping and verified PDF download.
/// Simulator PDFs must never be presented as CA-backed digital signatures.
/// </summary>
public sealed class DocuSignProvider : IESignProvider
{
    private static NotSupportedException Missing() => new("DocuSign is outside the simulator implementation; configure and implement a real provider before enabling it.");
    public Task<string> SendAsync(SigningRow session, IReadOnlyList<SignerSpec> signers, byte[] pdf, CancellationToken ct) => throw Missing();
    public Task<ProviderEvent> StatusAsync(string envelope, CancellationToken ct) => throw Missing();
    public Task CancelAsync(string envelope, CancellationToken ct) => throw Missing();
    public Task<byte[]> DownloadAsync(SignedDocument file, CancellationToken ct) => throw Missing();
}