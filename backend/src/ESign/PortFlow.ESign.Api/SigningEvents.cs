using PortFlow.Shared.Events;
namespace PortFlow.ESign.Api;

[Externalized("portflow.events::esign.started")]
public sealed record SigningStarted(EventMetadata Metadata, Guid SessionId, string DocumentType, Guid DocumentId) : IDomainEvent;
[Externalized("portflow.events::esign.completed")]
public sealed record SigningCompleted(EventMetadata Metadata, Guid SessionId, string DocumentType, Guid DocumentId,
    Guid SignedFileId, string SignedFileSha256) : IDomainEvent;
[Externalized("portflow.events::esign.failed")]
public sealed record SigningFailed(EventMetadata Metadata, Guid SessionId, string DocumentType, Guid DocumentId, string Reason) : IDomainEvent;
[Externalized("portflow.events::esign.needs-manual-retry")]
public sealed record SigningNeedsManualRetry(EventMetadata Metadata, Guid SessionId, string DocumentType, Guid DocumentId, string Reason) : IDomainEvent;
