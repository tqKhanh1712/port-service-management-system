using System.Security.Cryptography;
namespace PortFlow.ESign.Api;

public interface IDocumentRenderer
{
    string DocumentType { get; }
    Task<RenderedDocument> RenderAsync(Guid documentId, CancellationToken ct = default);
}
public sealed record RenderedDocument(string FileName, string ContentType, byte[] Content, bool Draft)
{
    public RenderedDocument(byte[] content, string fileName) : this(fileName, PDF, content, false) { }
    public const string PDF = "application/pdf";
    public string Sha256 => Convert.ToHexStringLower(SHA256.HashData(Content));
}
