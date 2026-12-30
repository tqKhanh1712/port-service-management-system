using Dapper;

using NodaTime;

using PortFlow.ESign.Api;
using PortFlow.Shared.Persistence;

namespace PortFlow.ESign.Infrastructure;

public sealed class SigningRow
{
    public Guid Id { get; set; }
    public string DocumentType { get; set; } = "";
    public Guid DocumentId { get; set; }
    public string Provider { get; set; } = "";
    public string? EnvelopeId { get; set; }
    public string Status { get; set; } = "";
    public Guid FileId { get; set; }
    public string FileSha256 { get; set; } = "";
    public Guid? SignedFileId { get; set; }
    public string? SignedFileSha256 { get; set; }
    public int Attempt { get; set; }
    public Instant NextAttemptAt { get; set; }
    public Instant? LastProviderUpdateAt { get; set; }
    public string? LastError { get; set; }
    public Instant ExpiresAt { get; set; }
    public Instant CreatedAt { get; set; }
    public Instant UpdatedAt { get; set; }
    public Guid CreatedBy { get; set; }
    public long Version { get; set; }
}

public sealed class SigningRepository(DbSession db)
{
    public const string Columns = """
        id, document_type AS DocumentType, document_id AS DocumentId, provider, envelope_id AS EnvelopeId,
        status, file_id AS FileId, file_sha256 AS FileSha256, signed_file_id AS SignedFileId,
        signed_file_sha256 AS SignedFileSha256, attempt, next_attempt_at AS NextAttemptAt,
        last_provider_update_at AS LastProviderUpdateAt, last_error AS LastError, expires_at AS ExpiresAt,
        created_at AS CreatedAt, updated_at AS UpdatedAt, created_by AS CreatedBy, version
        """;
    public async Task<SigningRow?> GetAsync(Guid id, CancellationToken ct, bool locked = false) =>
        await (await db.OpenAsync(ct)).QuerySingleOrDefaultAsync<SigningRow>(new CommandDefinition(
            $"SELECT {Columns} FROM esign.signing_session WHERE id=@id" + (locked ? " FOR UPDATE" : ""),
            new { id }, db.Transaction, cancellationToken: ct));
    public async Task<SigningRow?> EnvelopeAsync(string provider, string envelope, CancellationToken ct) =>
        await (await db.OpenAsync(ct)).QuerySingleOrDefaultAsync<SigningRow>(new CommandDefinition(
            $"SELECT {Columns} FROM esign.signing_session WHERE provider=@provider AND envelope_id=@envelope FOR UPDATE",
            new { provider, envelope }, db.Transaction, cancellationToken: ct));
    public async Task<int> ExecuteAsync(string sql, object? args, CancellationToken ct) =>
        await (await db.OpenAsync(ct)).ExecuteAsync(new CommandDefinition(sql, args, db.Transaction, cancellationToken: ct));
    public async Task<long> CountAsync(string type, Guid documentId, CancellationToken ct) =>
        await (await db.OpenAsync(ct)).ExecuteScalarAsync<long>(new CommandDefinition("SELECT count(*) FROM esign.signing_session WHERE document_type=@type AND document_id=@documentId", new { type, documentId }, db.Transaction, cancellationToken: ct));
    public async Task<List<SigningRow>> QueryAsync(string where, object args, CancellationToken ct) =>
        (await (await db.OpenAsync(ct)).QueryAsync<SigningRow>(new CommandDefinition(
            $"SELECT {Columns} FROM esign.signing_session {where}", args, db.Transaction, cancellationToken: ct))).ToList();
    public async Task<IReadOnlyList<SignerSpec>> SignersAsync(Guid id, CancellationToken ct) =>
        (await (await db.OpenAsync(ct)).QueryAsync<SignerSpec>(new CommandDefinition(
            "SELECT user_id AS UserId, name, email, signer_order AS \"Order\" FROM esign.signing_signer WHERE session_id=@id ORDER BY signer_order",
            new { id }, db.Transaction, cancellationToken: ct))).ToList();
    public Task LogAsync(SigningRow row, string? from, string source, bool applied, Instant now, CancellationToken ct, string? eventId = null) =>
        ExecuteAsync("""
            INSERT INTO esign.signing_event_log(session_id,source,provider_event_id,from_status,to_status,applied,at)
            VALUES(@Id,@source,@eventId,@from,@Status,@applied,@now)
            """, new { row.Id, source, eventId, from, row.Status, applied, now }, ct);
    public Task SaveAsync(SigningRow row, Instant now, CancellationToken ct) => ExecuteAsync("""
        UPDATE esign.signing_session SET status=@Status,envelope_id=@EnvelopeId,attempt=@Attempt,
        next_attempt_at=@NextAttemptAt,last_error=@LastError,last_error_at=CASE WHEN @LastError IS NULL THEN NULL ELSE @now END,
        last_provider_update_at=@LastProviderUpdateAt,signed_file_id=@SignedFileId,signed_file_sha256=@SignedFileSha256,
        updated_at=@now,version=version+1 WHERE id=@Id
        """, new
    {
        row.Id,
        row.Status,
        row.EnvelopeId,
        row.Attempt,
        row.NextAttemptAt,
        row.LastError,
        row.LastProviderUpdateAt,
        row.SignedFileId,
        row.SignedFileSha256,
        now
    }, ct);
    public async Task<SigningSessionView> ViewAsync(SigningRow row, CancellationToken ct)
    {
        var timeline = (await (await db.OpenAsync(ct)).QueryAsync<SigningEventView>(new CommandDefinition("""
            SELECT id,source,provider_event_id AS ProviderEventId,from_status AS FromStatus,to_status AS ToStatus,applied,at
            FROM esign.signing_event_log WHERE session_id=@Id ORDER BY at,id
            """, new { row.Id }, db.Transaction, cancellationToken: ct))).ToList();
        return new(row.Id, row.DocumentType, row.DocumentId, row.Provider, row.EnvelopeId, row.Status, row.FileId, row.FileSha256,
            row.SignedFileId, row.SignedFileSha256, row.Attempt, row.NextAttemptAt, row.LastError, row.ExpiresAt, row.CreatedAt, row.Version,
            await SignersAsync(row.Id, ct), timeline);
    }
}