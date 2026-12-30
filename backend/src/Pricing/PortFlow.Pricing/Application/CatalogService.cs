using System.Text.RegularExpressions;

using PortFlow.Shared.Audit;
using PortFlow.Pricing.Api;
using PortFlow.Pricing.Domain;
using PortFlow.Pricing.Infrastructure;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Security;

namespace PortFlow.Pricing.Application;

public sealed class CatalogService(
    PricingStore db,
    ITransactionRunner tx,
    ICurrentUserProvider users,
    IAuditAppender audit) : IServiceCatalogQuery, IServiceReferenceRegistry
{
    private static readonly HashSet<string> ValidUoms =
        ["CONT20", "CONT40", "CONT45", "TEU", "TON", "TRIP", "DAY", "CONT_DAY", "SET"];

    private const string ServiceSelect = @"
        SELECT s.id,
               s.code,
               s.name,
               g.code AS GroupCode,
               s.uom,
               s.default_tax_rate AS DefaultTaxRate,
               s.mandatory_default AS MandatoryDefault,
               s.active
        FROM pricing.service s
        JOIN pricing.service_group g ON g.id = s.group_id";

    public Task<List<ServiceGroup>> GroupsAsync(CancellationToken ct = default) =>
        db.QueryAsync<ServiceGroup>(
            "SELECT id, code, name, active FROM pricing.service_group ORDER BY code",
            ct: ct);

    public async Task<IReadOnlyList<ServiceItem>> ServicesAsync(
        string? groupCode = null,
        bool? active = null,
        string? q = null,
        CancellationToken ct = default)
    {
        var search = string.IsNullOrWhiteSpace(q) ? null : $"%{q.Trim()}%";
        return await db.QueryAsync<ServiceItem>($@"
            {ServiceSelect}
            WHERE (@groupCode::text IS NULL OR g.code = @groupCode)
              AND (@active::boolean IS NULL OR s.active = @active)
              AND (@search::text IS NULL OR s.code ILIKE @search OR s.name ILIKE @search)
            ORDER BY s.code",
            new { groupCode, active, search },
            ct);
    }

    public async Task<ServiceItem?> ByCodeAsync(string code, CancellationToken ct = default) =>
        (await ByCodesAsync([code], ct)).GetValueOrDefault(code);

    public async Task<IReadOnlyDictionary<string, ServiceItem>> ByCodesAsync(
        IReadOnlyCollection<string> codes,
        CancellationToken ct = default)
    {
        if (codes.Count == 0)
            return new Dictionary<string, ServiceItem>();

        var rows = await db.QueryAsync<ServiceItem>(
            $"{ServiceSelect} WHERE s.code = ANY(@codes)",
            new { codes = codes.Distinct().ToArray() },
            ct);
        return rows.ToDictionary(s => s.Code);
    }

    public async Task<string> UomOfAsync(string code, CancellationToken ct = default) =>
        (await ByCodeAsync(code, ct))?.Uom
        ?? throw new DomainException(PricingErrorCode.NotFound, "Không tìm thấy dịch vụ.");

    public async Task<IReadOnlyList<ServiceItem>> MandatoryServicesAsync(CancellationToken ct = default) =>
        await db.QueryAsync<ServiceItem>(
            $"{ServiceSelect} WHERE s.active AND s.mandatory_default ORDER BY s.code",
            ct: ct);

    public Task<ServiceGroup> CreateGroupAsync(GroupInput input, CancellationToken ct = default) =>
        tx.ExecuteAsync(async token =>
        {
            var name = RequireText(input.Name, 255, "Tên nhóm dịch vụ không hợp lệ.");
            if (input.Code is null || !Regex.IsMatch(input.Code, "^[A-Z0-9_]{2,40}$"))
                throw new DomainException(SysErrorCode.SYS_VALIDATION, "Mã nhóm gồm 2–40 chữ hoa, chữ số hoặc dấu gạch dưới.");

            var user = users.Current();
            var id = Guid.CreateVersion7();
            await db.ExecuteAsync(
                "INSERT INTO pricing.service_group(id, code, name, created_by) VALUES(@id, @Code, @name, @actor)",
                new { id, input.Code, name, actor = user.Id },
                token);
            var created = new ServiceGroup(id, input.Code, name, true);
            await audit.AppendAsync(new(AuditKind.BUSINESS, user.Id == Guid.Empty ? null : user.Id,
                string.IsNullOrWhiteSpace(user.FullName) ? "Hệ thống" : user.FullName,
                "SERVICE_GROUP", id, "SERVICE_GROUP", id, "SERVICE_GROUP_CREATED",
                ToStatus: "ACTIVE", After: created), token);
            return created;
        }, ct);

    public Task<ServiceItem> CreateServiceAsync(ServiceInput input, CancellationToken ct = default) =>
        tx.ExecuteAsync(async token =>
        {
            var name = ValidateServiceInput(input);
            if (input.Code is null || !Regex.IsMatch(input.Code, "^[A-Z0-9_-]{2,40}$"))
                throw new DomainException(SysErrorCode.SYS_VALIDATION, "Mã dịch vụ gồm 2–40 chữ hoa, chữ số, dấu gạch dưới hoặc gạch ngang.");

            var group = (await GroupsAsync(token)).SingleOrDefault(g => g.Code == input.GroupCode && g.Active)
                ?? throw new DomainException(PricingErrorCode.ScopeInvalid, "Nhóm dịch vụ không tồn tại hoặc đã ngưng.");

            var user = users.Current();
            var id = Guid.CreateVersion7();
            await db.ExecuteAsync(@"
                INSERT INTO pricing.service(id, code, name, group_id, uom, default_tax_rate, mandatory_default, created_by)
                VALUES(@id, @Code, @name, @groupId, @Uom, @DefaultTaxRate, @MandatoryDefault, @actor)",
                new
                {
                    id,
                    input.Code,
                    name,
                    groupId = group.Id,
                    input.Uom,
                    input.DefaultTaxRate,
                    input.MandatoryDefault,
                    actor = user.Id,
                },
                token);

            var created = (await ServicesAsync(q: input.Code, ct: token)).Single(s => s.Id == id);
            await audit.AppendAsync(new(AuditKind.BUSINESS, user.Id == Guid.Empty ? null : user.Id,
                string.IsNullOrWhiteSpace(user.FullName) ? "Hệ thống" : user.FullName,
                "SERVICE", id, "SERVICE", id, "SERVICE_CREATED",
                ToStatus: "ACTIVE", After: created), token);
            return created;
        }, ct);

    public Task<ServiceItem> UpdateServiceAsync(Guid id, ServiceInput input, CancellationToken ct = default) =>
        tx.ExecuteAsync(async token =>
        {
            var name = ValidateServiceInput(input);

            // Serialize UoM check and catalog edits on the same service row.
            await db.QueryAsync<Guid>("SELECT id FROM pricing.service WHERE id = @id FOR UPDATE", new { id }, token);
            var existing = (await ServicesAsync(ct: token)).SingleOrDefault(s => s.Id == id)
                ?? throw new DomainException(PricingErrorCode.NotFound, "Không tìm thấy dịch vụ.");

            if (existing.Uom != input.Uom)
            {
                var used = (await db.QueryAsync<bool>(@"
                    SELECT EXISTS(SELECT 1 FROM pricing.price_list_line WHERE service_code = @Code)
                        OR EXISTS(SELECT 1 FROM contract.contract_service WHERE service_code = @Code)
                        OR EXISTS(SELECT 1 FROM pricing.service_reference WHERE service_code = @Code)",
                    new { existing.Code },
                    token)).Single();
                if (used)
                    throw new DomainException(PricingErrorCode.ServiceInUse, "Dịch vụ đã được sử dụng; không thể đổi đơn vị tính.");
            }

            var user = users.Current();
            await db.ExecuteAsync(@"
                UPDATE pricing.service
                SET name = @name,
                    uom = @Uom,
                    default_tax_rate = @DefaultTaxRate,
                    mandatory_default = @MandatoryDefault,
                    updated_at = now(),
                    updated_by = @actor,
                    version = version + 1
                WHERE id = @id",
                new
                {
                    id,
                    name,
                    input.Uom,
                    input.DefaultTaxRate,
                    input.MandatoryDefault,
                    actor = user.Id,
                },
                token);

            var updated = (await ServicesAsync(ct: token)).Single(s => s.Id == id);
            await audit.AppendAsync(new(AuditKind.BUSINESS, user.Id == Guid.Empty ? null : user.Id,
                string.IsNullOrWhiteSpace(user.FullName) ? "Hệ thống" : user.FullName,
                "SERVICE", id, "SERVICE", id, "SERVICE_UPDATED",
                FromStatus: existing.Active ? "ACTIVE" : "INACTIVE",
                ToStatus: updated.Active ? "ACTIVE" : "INACTIVE",
                Before: existing, After: updated), token);
            return updated;
        }, ct);

    public Task<ServiceItem> DeactivateServiceAsync(Guid id, CancellationToken ct = default) =>
        tx.ExecuteAsync(async token =>
        {
            var user = users.Current();
            await db.QueryAsync<Guid>("SELECT id FROM pricing.service WHERE id = @id FOR UPDATE", new { id }, token);
            var existing = (await ServicesAsync(ct: token)).SingleOrDefault(s => s.Id == id)
                ?? throw new DomainException(PricingErrorCode.NotFound, "Không tìm thấy dịch vụ.");

            await db.ExecuteAsync(@"
                UPDATE pricing.service
                SET active = false,
                    updated_at = now(),
                    updated_by = @actor,
                    version = version + 1
                WHERE id = @id",
                new { id, actor = user.Id },
                token);

            var updated = (await ServicesAsync(ct: token)).Single(s => s.Id == id);
            await audit.AppendAsync(new(AuditKind.BUSINESS, user.Id == Guid.Empty ? null : user.Id,
                string.IsNullOrWhiteSpace(user.FullName) ? "Hệ thống" : user.FullName,
                "SERVICE", id, "SERVICE", id, "SERVICE_DEACTIVATED",
                FromStatus: existing.Active ? "ACTIVE" : "INACTIVE",
                ToStatus: "INACTIVE",
                Before: existing, After: updated), token);
            return updated;
        }, ct);

    public Task MarkReferencedAsync(
        IReadOnlyCollection<string> serviceCodes,
        string documentType,
        Guid documentId,
        CancellationToken ct = default) =>
        tx.ExecuteAsync(async token =>
        {
            var normalizedType = RequireText(documentType, 40, "Loại chứng từ tham chiếu dịch vụ không hợp lệ.");
            if (documentId == Guid.Empty)
                throw new DomainException(SysErrorCode.SYS_VALIDATION, "Thiếu mã chứng từ tham chiếu dịch vụ.");

            var codes = serviceCodes
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .Select(c => c.Trim())
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            if (codes.Length == 0)
                return;

            var existing = await db.QueryAsync<string>(
                "SELECT code FROM pricing.service WHERE code = ANY(@codes) ORDER BY id FOR SHARE",
                new { codes },
                token);
            if (existing.Count != codes.Length)
                throw new DomainException(PricingErrorCode.NotFound, "Có mã dịch vụ tham chiếu không tồn tại.");

            await db.ExecuteAsync(@"
                INSERT INTO pricing.service_reference(service_code, document_type, document_id)
                SELECT unnest(@codes::text[]), @normalizedType, @documentId
                ON CONFLICT DO NOTHING",
                new { codes, normalizedType, documentId },
                token);
        }, ct);

    private static string ValidateServiceInput(ServiceInput input)
    {
        var name = RequireText(input.Name, 255, "Tên dịch vụ không hợp lệ.");
        if (input.Uom is null || !ValidUoms.Contains(input.Uom))
            throw new DomainException(SysErrorCode.SYS_VALIDATION, "Đơn vị tính (UOM) không hợp lệ.");
        if (input.DefaultTaxRate < 0 || input.DefaultTaxRate >= 1)
            throw new DomainException(SysErrorCode.SYS_VALIDATION, "Thuế suất mặc định phải nằm trong khoảng [0, 1).");
        return name;
    }

    private static string RequireText(string? value, int maxLength, string message)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > maxLength)
            throw new DomainException(SysErrorCode.SYS_VALIDATION, message);
        return trimmed;
    }
}
