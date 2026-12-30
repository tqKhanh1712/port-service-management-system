using Dapper;
using Microsoft.AspNetCore.Http;
using NodaTime;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Id;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Security;
using PortFlow.Shared.Time;

namespace PortFlow.Shared.Attachment;

public sealed class DefaultAttachmentService : IAttachmentService
{
    internal const long MaxSize = 25L * 1024 * 1024;

    private static readonly Dictionary<string, string[]> Allowed = new()
    {
        ["application/pdf"] = ["pdf"],
        ["application/vnd.openxmlformats-officedocument.wordprocessingml.document"] = ["docx"],
        ["application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"] = ["xlsx"],
        ["image/png"] = ["png"],
        ["image/jpeg"] = ["jpg", "jpeg"],
    };

    private const string Columns = """
        id AS Id, entity_type AS EntityType, entity_id AS EntityId, file_name AS FileName,
        content_type AS ContentType, sha256 AS Sha256, size AS Size, uploaded_by AS UploadedBy,
        uploaded_at AS UploadedAt, locked AS Locked
        """;

    private readonly DbSession _session;
    private readonly ITransactionRunner _tx;
    private readonly IObjectStorage _storage;
    private readonly ICurrentUserProvider _users;
    private readonly IBusinessClock _clock;
    private readonly Dictionary<string, IAttachmentAccessPolicy> _policies;

    internal DefaultAttachmentService(DbSession session, ITransactionRunner tx, IObjectStorage storage,
        ICurrentUserProvider users, IBusinessClock clock, IEnumerable<IAttachmentAccessPolicy> policies)
    {
        _session = session;
        _tx = tx;
        _storage = storage;
        _users = users;
        _clock = clock;
        _policies = policies.ToDictionary(p => p.EntityType);
    }

    public Task<AttachmentRef> UploadAsync(string entityType, Guid entityId, IFormFile file, CancellationToken ct = default) =>
        _tx.ExecuteAsync(async token =>
        {
            var policy = PolicyFor(entityType);
            await policy.CheckCanUploadAsync(entityId, token);
            if (file.Length == 0)
            {
                throw new DomainException(SysErrorCode.SYS_VALIDATION, "Tệp tải lên đang rỗng");
            }
            if (file.Length > MaxSize)
            {
                throw new DomainException(SysErrorCode.SYS_FILE_TOO_LARGE, "Tệp vượt quá giới hạn 25 MB");
            }
            var (contentType, extension) = RequireAllowedType(file);
            await ValidateMagicBytesAsync(file, extension, token);

            var id = UuidV7.Next();
            var now = _clock.Now();
            var docCode = await policy.ResolveDocumentCodeAsync(entityId, token);
            var safeCode = SanitizeCode(docCode);
            var fileName = PrefixDocumentCode(SafeFileName(file.FileName), safeCode);
            var storageKey = StorageKey(entityType, safeCode, id, now);
            var sha256 = await StoreAsync(storageKey, file, contentType, token);
            _session.AfterCompletion(committed => committed ? Task.CompletedTask : _storage.DeleteAsync(storageKey));

            var uploader = _users.Current().Id;
            var connection = await _session.OpenAsync(token);
            await connection.ExecuteAsync(new CommandDefinition("""
                INSERT INTO shared.attachment
                  (id, entity_type, entity_id, file_name, content_type, storage_key, sha256, size, uploaded_by, uploaded_at)
                VALUES (@id, @entityType, @entityId, @fileName, @contentType, @storageKey, @sha256, @size, @uploader, @now)
                """, new { id, entityType, entityId, fileName, contentType, storageKey, sha256, size = file.Length, uploader, now },
                _session.Transaction, cancellationToken: token));
            return new AttachmentRef(id, entityType, entityId, fileName, contentType, sha256, file.Length, uploader, now,
                false);
        }, ct);

    public async Task<AttachmentRef?> FindAsync(Guid attachmentId, CancellationToken ct = default)
    {
        var connection = await _session.OpenAsync(ct);
        return await connection.QuerySingleOrDefaultAsync<AttachmentRef>(new CommandDefinition(
            $"SELECT {Columns} FROM shared.attachment WHERE id = @attachmentId",
            new { attachmentId }, _session.Transaction, cancellationToken: ct));
    }

    public async Task<IReadOnlyList<AttachmentRef>> ListAsync(string entityType, Guid entityId, CancellationToken ct = default)
    {
        var connection = await _session.OpenAsync(ct);
        var rows = await connection.QueryAsync<AttachmentRef>(new CommandDefinition($"""
            SELECT {Columns} FROM shared.attachment WHERE entity_type = @entityType AND entity_id = @entityId
            ORDER BY uploaded_at
            """, new { entityType, entityId }, _session.Transaction, cancellationToken: ct));
        return rows.ToList();
    }

    public async Task<Uri> PresignedDownloadAsync(Guid attachmentId, TimeSpan ttl, CancellationToken ct = default)
    {
        var connection = await _session.OpenAsync(ct);
        var key = await connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition(
                      "SELECT storage_key FROM shared.attachment WHERE id = @attachmentId",
                      new { attachmentId }, _session.Transaction, cancellationToken: ct))
                  ?? throw new DomainException(SysErrorCode.SYS_NOT_FOUND, "Attachment not found");
        return await _storage.PresignedGetAsync(key, ttl);
    }

    public Task DeleteAsync(Guid attachmentId, CancellationToken ct = default) =>
        _tx.ExecuteAsync(async token =>
        {
            var connection = await _session.OpenAsync(token);
            var row = await connection.QuerySingleOrDefaultAsync<AttachmentDeleteRow>(
                new CommandDefinition("""
                    SELECT id AS Id, entity_type AS EntityType, entity_id AS EntityId, storage_key AS StorageKey, locked AS Locked
                    FROM shared.attachment WHERE id = @attachmentId
                    """, new { attachmentId }, _session.Transaction, cancellationToken: token))
                ?? throw new DomainException(SysErrorCode.SYS_NOT_FOUND, "Không tìm thấy tệp đính kèm");
            if (row.Locked)
            {
                throw new DomainException(SysErrorCode.SYS_DATA_INTEGRITY, "Tệp đã bị khóa sau khi phê duyệt, không thể xóa.");
            }
            await PolicyFor(row.EntityType).CheckCanUploadAsync(row.EntityId, token);
            await connection.ExecuteAsync(new CommandDefinition(
                "DELETE FROM shared.attachment WHERE id = @attachmentId AND locked = false",
                new { attachmentId }, _session.Transaction, cancellationToken: token));
            var key = row.StorageKey;
            _session.AfterCompletion(committed => committed ? _storage.DeleteAsync(key) : Task.CompletedTask);
        }, ct);

    public Task LockAllAsync(string entityType, Guid entityId, CancellationToken ct = default) =>
        _tx.ExecuteAsync(async token =>
        {
            var connection = await _session.OpenAsync(token);
            await connection.ExecuteAsync(new CommandDefinition(
                "UPDATE shared.attachment SET locked = true WHERE entity_type = @entityType AND entity_id = @entityId",
                new { entityType, entityId }, _session.Transaction, cancellationToken: token));
        }, ct);

    public Task<int> CleanupSupersededDraftsAsync(string entityType, Guid entityId, CancellationToken ct = default) =>
        _tx.ExecuteAsync(async token =>
        {
            var connection = await _session.OpenAsync(token);
            var rows = (await connection.QueryAsync<(Guid Id, string FileName, string StorageKey, Instant UploadedAt, bool Locked)>(
                new CommandDefinition("""
                    SELECT id AS Id, file_name AS FileName, storage_key AS StorageKey, uploaded_at AS UploadedAt, locked AS Locked
                    FROM shared.attachment
                    WHERE entity_type = @entityType AND entity_id = @entityId
                    ORDER BY uploaded_at DESC, id DESC
                    """, new { entityType, entityId }, _session.Transaction, cancellationToken: token))).ToList();
            // Giữ lại phiên bản mới nhất cho mỗi tên tệp; xóa các bản nháp bị tải đè cũ hơn trên server
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var toRemove = new List<(Guid Id, string StorageKey)>();
            foreach (var row in rows)
            {
                if (!seenNames.Add(row.FileName) && !row.Locked)
                {
                    toRemove.Add((row.Id, row.StorageKey));
                }
            }
            if (toRemove.Count == 0) return 0;
            var ids = toRemove.Select(x => x.Id).ToArray();
            await connection.ExecuteAsync(new CommandDefinition(
                "DELETE FROM shared.attachment WHERE id = ANY(@ids) AND locked = false",
                new { ids }, _session.Transaction, cancellationToken: token));
            var keys = toRemove.Select(x => x.StorageKey).ToArray();
            _session.AfterCompletion(async committed =>
            {
                if (!committed) return;
                foreach (var key in keys)
                {
                    try { await _storage.DeleteAsync(key); } catch { /* best-effort object cleanup */ }
                }
            });
            return toRemove.Count;
        }, ct);

    internal IAttachmentAccessPolicy PolicyFor(string entityType) =>
        _policies.GetValueOrDefault(entityType)
        ?? throw new DomainException(SysErrorCode.SYS_ATTACHMENT_ENTITY_UNSUPPORTED,
            $"Record type '{entityType}' does not support attachments");

    private async Task<string> StoreAsync(string storageKey, IFormFile file, string contentType, CancellationToken ct)
    {
        await using var hashing = new HashingReadStream(file.OpenReadStream());
        await _storage.PutAsync(storageKey, hashing, file.Length, contentType, ct);
        return hashing.HexDigest();
    }

    private static (string ContentType, string Extension) RequireAllowedType(IFormFile file)
    {
        var contentType = (file.ContentType ?? "").ToLowerInvariant();
        var name = (file.FileName ?? "").ToLowerInvariant();
        var extension = name.Contains('.') ? name[(name.LastIndexOf('.') + 1)..] : "";
        if (!Allowed.TryGetValue(contentType, out var extensions) || !extensions.Contains(extension))
        {
            throw new DomainException(SysErrorCode.SYS_FILE_TYPE_NOT_ALLOWED,
                "Chỉ chấp nhận các định dạng PDF, DOCX, XLSX, PNG, JPG.");
        }
        return (contentType, extension);
    }

    private static async Task ValidateMagicBytesAsync(IFormFile file, string extension, CancellationToken ct)
    {
        await using var stream = file.OpenReadStream();
        var header = new byte[8];
        var read = await stream.ReadAsync(header.AsMemory(0, header.Length), ct);
        var valid = extension switch
        {
            "pdf" => read >= 5 && header[0] == 0x25 && header[1] == 0x50 && header[2] == 0x44 && header[3] == 0x46 && header[4] == 0x2D, // %PDF-
            "docx" or "xlsx" => read >= 4 && header[0] == 0x50 && header[1] == 0x4B && header[2] == 0x03 && header[3] == 0x04,          // PK\x03\x04
            "png" => read >= 8 && header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47
                     && header[4] == 0x0D && header[5] == 0x0A && header[6] == 0x1A && header[7] == 0x0A,
            "jpg" or "jpeg" => read >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF,
            _ => false,
        };
        if (!valid)
        {
            throw new DomainException(SysErrorCode.SYS_FILE_TYPE_NOT_ALLOWED,
                $"Nội dung tệp không khớp với định dạng .{extension.ToUpperInvariant()} hợp lệ.");
        }
    }

    private static string StorageKey(string entityType, string? docCode, Guid id, Instant now)
    {
        var date = now.InUtc();
        var prefix = string.IsNullOrEmpty(docCode) ? "" : $"{docCode}/";
        return $"{entityType.ToLowerInvariant()}/{date.Year}/{date.Month:00}/{prefix}{id}";
    }

    private static string? SanitizeCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        var chars = code.Trim().Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '-').ToArray();
        var sanitized = new string(chars).Trim('-');
        return sanitized.Length > 0 ? sanitized : null;
    }

    private static string PrefixDocumentCode(string fileName, string? docCode)
    {
        if (string.IsNullOrEmpty(docCode)) return fileName;
        if (fileName.StartsWith(docCode + "_", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith(docCode + "-", StringComparison.OrdinalIgnoreCase))
        {
            return fileName;
        }
        var prefixed = $"{docCode}_{fileName}";
        return prefixed.Length > 255 ? prefixed[..255] : prefixed;
    }

    private sealed record AttachmentDeleteRow(Guid Id, string EntityType, Guid EntityId, string StorageKey, bool Locked);

    private static string SafeFileName(string? original)
    {
        if (string.IsNullOrWhiteSpace(original))
        {
            return "file";
        }
        var name = original.Replace('\\', '/');
        name = name[(name.LastIndexOf('/') + 1)..];
        return name.Length > 255 ? name[^255..] : name;
    }
}
