using NodaTime;

using PortFlow.Contract.Domain;
using PortFlow.Contract.Infrastructure.Pdf;
using PortFlow.Customer.Api;

namespace PortFlow.Contract.Application;

// Internal render input, not a public integration DTO. Model contains resolved text/company data as printed.
internal sealed record ApprovedDocumentSnapshot(int SchemaVersion, string DocumentType, Guid DocumentId, int Revision,
    Instant ApprovedAt, ContractPrintSnapshot Contract, CustomerSummary? Customer, AddendumPrintSnapshot? Addendum,
    IReadOnlyList<AttachmentPrintSnapshot> Attachments, PdfDocumentModel Model, string? SubmitConfigSnapshot = null);

internal sealed record ContractPrintSnapshot(Guid Id, string Number, Guid CustomerId, string Title,
    LocalDate EffectiveFrom, LocalDate EffectiveTo, decimal Value, string Currency, PaymentTerms PaymentTerms,
    string? ServiceTerms, IReadOnlyList<ServicePrintSnapshot> Services);

internal sealed record ServicePrintSnapshot(string ServiceCode, string Name, bool Mandatory,
    LocalDate? ValidFrom, Guid? SourceAddendumId);

internal sealed record AddendumPrintSnapshot(string Number, AddendumType Type, LocalDate EffectiveFrom,
    AddendumChanges Changes, LocalDate? OldEffectiveTo, LocalDate? NewEffectiveTo);

internal sealed record AttachmentPrintSnapshot(Guid Id, string FileName, string ContentType, string Sha256, long Size);