using NodaTime;
namespace PortFlow.Contract.Infrastructure;

internal sealed class DocumentSigningBinding
{
    public Guid SessionId { get; private set; }
    public Guid ApprovedDocumentId { get; private set; }
    public Instant BoundAt { get; private set; }
    private DocumentSigningBinding() { }
    internal DocumentSigningBinding(Guid session, Guid artifact, Instant now) { SessionId = session; ApprovedDocumentId = artifact; BoundAt = now; }
}