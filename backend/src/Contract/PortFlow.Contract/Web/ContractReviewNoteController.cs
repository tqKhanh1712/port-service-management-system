using Dapper;
using Microsoft.AspNetCore.Mvc;
using NodaTime;
using PortFlow.Contract.Application;
using PortFlow.Identity.Api;
using PortFlow.Shared.Audit;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Id;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Security;

namespace PortFlow.Contract.Web;

public sealed class ReviewNoteDto
{
    public Guid Id { get; set; }
    public string DocumentType { get; set; } = "";
    public Guid DocumentId { get; set; }
    public string? SectionRef { get; set; }
    public string Content { get; set; } = "";
    public Guid AuthorId { get; set; }
    public string AuthorName { get; set; } = "";
    public bool Resolved { get; set; }
    public Guid? ResolvedBy { get; set; }
    public Instant? ResolvedAt { get; set; }
    public Instant CreatedAt { get; set; }
}

public sealed record CreateReviewNoteRequest(string? SectionRef, string Content);

[ApiController]
[Route("api/v1")]
public sealed class ContractReviewNoteController(
    ContractAccess access,
    DbSession session,
    ITransactionRunner tx,
    ICurrentUserProvider users,
    IAuditAppender audit) : ControllerBase
{
    private CancellationToken Ct => HttpContext.RequestAborted;

    [HttpGet("contracts/{id:guid}/review-notes"), RequirePermission(Permission.CONTRACT_READ)]
    public async Task<IReadOnlyList<ReviewNoteDto>> ListContractNotes(Guid id)
    {
        await access.ContractAsync(users.Current(), id, Ct);
        return await ListAsync("CONTRACT", id);
    }

    [HttpPost("contracts/{id:guid}/review-notes"), RequirePermission(Permission.CONTRACT_READ)]
    public async Task<ActionResult<ReviewNoteDto>> AddContractNote(Guid id, CreateReviewNoteRequest request)
    {
        await access.ContractAsync(users.Current(), id, Ct);
        var created = await AddAsync("CONTRACT", id, request);
        return StatusCode(201, created);
    }

    [HttpPatch("contracts/{id:guid}/review-notes/{noteId:guid}/resolve"), RequirePermission(Permission.CONTRACT_READ)]
    public async Task<ReviewNoteDto> ResolveContractNote(Guid id, Guid noteId, [FromQuery] bool resolved = true)
    {
        await access.ContractAsync(users.Current(), id, Ct);
        return await ResolveAsync("CONTRACT", id, noteId, resolved);
    }

    [HttpGet("addenda/{id:guid}/review-notes"), RequirePermission(Permission.CONTRACT_READ)]
    public async Task<IReadOnlyList<ReviewNoteDto>> ListAddendumNotes(Guid id)
    {
        await access.AddendumAsync(users.Current(), id, Ct);
        return await ListAsync("ADDENDUM", id);
    }

    [HttpPost("addenda/{id:guid}/review-notes"), RequirePermission(Permission.CONTRACT_READ)]
    public async Task<ActionResult<ReviewNoteDto>> AddAddendumNote(Guid id, CreateReviewNoteRequest request)
    {
        await access.AddendumAsync(users.Current(), id, Ct);
        var created = await AddAsync("ADDENDUM", id, request);
        return StatusCode(201, created);
    }

    [HttpPatch("addenda/{id:guid}/review-notes/{noteId:guid}/resolve"), RequirePermission(Permission.CONTRACT_READ)]
    public async Task<ReviewNoteDto> ResolveAddendumNote(Guid id, Guid noteId, [FromQuery] bool resolved = true)
    {
        await access.AddendumAsync(users.Current(), id, Ct);
        return await ResolveAsync("ADDENDUM", id, noteId, resolved);
    }

    private async Task<IReadOnlyList<ReviewNoteDto>> ListAsync(string type, Guid docId)
    {
        var conn = await session.OpenAsync(Ct);
        var rows = await conn.QueryAsync<ReviewNoteDto>(new CommandDefinition("""
            SELECT id AS Id, document_type AS DocumentType, document_id AS DocumentId,
                   section_ref AS SectionRef, content AS Content, author_id AS AuthorId,
                   author_name AS AuthorName, resolved AS Resolved, resolved_by AS ResolvedBy,
                   resolved_at AS ResolvedAt, created_at AS CreatedAt
            FROM contract.review_note
            WHERE document_type = @type AND document_id = @docId
            ORDER BY resolved ASC, created_at DESC
            """, new { type, docId }, session.Transaction, cancellationToken: Ct));
        return rows.ToList();
    }

    private Task<ReviewNoteDto> AddAsync(string type, Guid docId, CreateReviewNoteRequest request) =>
        tx.ExecuteAsync(async token =>
        {
            var content = (request.Content ?? "").Trim();
            if (content.Length < 3)
                throw new DomainException(SysErrorCode.SYS_VALIDATION, "Nội dung ghi chú chỉnh sửa phải có ít nhất 3 ký tự.");
            var sectionRef = string.IsNullOrWhiteSpace(request.SectionRef) ? null : request.SectionRef.Trim();
            if (sectionRef is { Length: > 120 }) sectionRef = sectionRef[..120];
            var actor = users.Current();
            var id = UuidV7.Next();
            var now = SystemClock.Instance.GetCurrentInstant();
            var conn = await session.OpenAsync(token);
            await conn.ExecuteAsync(new CommandDefinition("""
                INSERT INTO contract.review_note
                  (id, document_type, document_id, section_ref, content, author_id, author_name, resolved, created_at)
                VALUES (@id, @type, @docId, @sectionRef, @content, @authorId, @authorName, false, @now)
                """, new { id, type, docId, sectionRef, content, authorId = actor.Id, authorName = actor.FullName, now },
                session.Transaction, cancellationToken: token));
            await audit.AppendAsync(new(AuditKind.BUSINESS, actor.Id, actor.FullName, "REVIEW_NOTE", id,
                type, docId, "REVIEW_NOTE_ADDED", Note: sectionRef is null ? content : $"[{sectionRef}] {content}"), token);
            return new ReviewNoteDto
            {
                Id = id,
                DocumentType = type,
                DocumentId = docId,
                SectionRef = sectionRef,
                Content = content,
                AuthorId = actor.Id,
                AuthorName = actor.FullName,
                Resolved = false,
                ResolvedBy = null,
                ResolvedAt = null,
                CreatedAt = now,
            };
        }, Ct);

    private Task<ReviewNoteDto> ResolveAsync(string type, Guid docId, Guid noteId, bool resolved) =>
        tx.ExecuteAsync(async token =>
        {
            var actor = users.Current();
            var conn = await session.OpenAsync(token);
            var resolvedBy = resolved ? actor.Id : (Guid?)null;
            var resolvedAt = resolved ? SystemClock.Instance.GetCurrentInstant() : (Instant?)null;
            var row = await conn.QuerySingleOrDefaultAsync<ReviewNoteDto>(new CommandDefinition("""
                UPDATE contract.review_note
                SET resolved = @resolved, resolved_by = @resolvedBy, resolved_at = @resolvedAt
                WHERE id = @noteId AND document_type = @type AND document_id = @docId
                RETURNING id AS Id, document_type AS DocumentType, document_id AS DocumentId,
                          section_ref AS SectionRef, content AS Content, author_id AS AuthorId,
                          author_name AS AuthorName, resolved AS Resolved, resolved_by AS ResolvedBy,
                          resolved_at AS ResolvedAt, created_at AS CreatedAt
                """, new { noteId, type, docId, resolved, resolvedBy, resolvedAt },
                session.Transaction, cancellationToken: token))
                ?? throw new DomainException(SysErrorCode.SYS_NOT_FOUND, "Không tìm thấy ghi chú chỉnh sửa.");
            return row;
        }, Ct);
}
