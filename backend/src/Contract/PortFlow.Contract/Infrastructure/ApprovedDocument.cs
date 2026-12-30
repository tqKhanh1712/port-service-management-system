using System.Security.Cryptography;
using NodaTime;
using PortFlow.ESign.Api;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Id;

namespace PortFlow.Contract.Infrastructure;

internal sealed class ApprovedDocument
{
    public Guid Id { get; private set; }
    public string DocumentType { get; private set; } = "";
    public Guid DocumentId { get; private set; }
    public int Revision { get; private set; }
    public string SnapshotJson { get; private set; } = "{}";
    public int SnapshotVersion { get; private set; }
    public string RendererVersion { get; private set; } = "";
    public byte[] PdfBytes { get; private set; } = [];
    public string Sha256 { get; private set; } = "";
    public string FileName { get; private set; } = "";
    public string ContentType { get; private set; } = RenderedDocument.PDF;
    public Instant ApprovedAt { get; private set; }

    private ApprovedDocument() { }

    internal static ApprovedDocument Create(string type, Guid id, int revision, string snapshot, int snapshotVersion,
        string rendererVersion, string fileName, byte[] pdf, Instant approvedAt)
    {
        if (pdf.Length == 0)
            throw new InvalidOperationException("Cannot freeze an empty PDF");
        return new()
        {
            Id = UuidV7.Next(), DocumentType = type, DocumentId = id, Revision = revision,
            SnapshotJson = snapshot, SnapshotVersion = snapshotVersion, RendererVersion = rendererVersion,
            PdfBytes = pdf.ToArray(), Sha256 = Hash(pdf), FileName = fileName, ApprovedAt = approvedAt
        };
    }

    internal RenderedDocument Read()
    {
        if (Hash(PdfBytes) != Sha256)
            throw new DomainException(SysErrorCode.SYS_DATA_INTEGRITY, "Approved original PDF checksum does not match");
        return new(FileName, ContentType, PdfBytes.ToArray(), false);
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
