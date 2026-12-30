using System.Text.Json;
using Dapper;
using NodaTime;
using PortFlow.Customer.Api;
using PortFlow.Customer.Domain;
using PortFlow.Shared.Config;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Web;

namespace PortFlow.Customer.Infrastructure;

public sealed record CustomerListItem(Guid Id, string Code, string Name, string TaxCode, string? Address,
    string Status, Guid OwnerDepartmentId, long Version, Instant CreatedAt, Instant UpdatedAt);

public sealed record CustomerSearch(string? Q = null, string? Status = null, int Page = 0, int Size = 20,
    string? Sort = null)
{
    public void Validate()
    {
        if (Page < 0 || Size is < 1 or > 100 || (long)Page * Size > int.MaxValue || Q?.Length > 200
            || (Status is not null && Status is not ("ACTIVE" or "SUSPENDED")))
            throw new DomainException(SysErrorCode.SYS_VALIDATION, "Invalid search, status or pagination (size 1–100)");
        _ = OrderBy();
    }

    public string OrderBy()
    {
        var parts = (Sort ?? "createdAt,desc").Split(',');
        var column = parts[0] switch
        {
            "code" => "code", "name" => "name", "taxCode" => "tax_code", "status" => "status",
            "createdAt" => "created_at", "updatedAt" => "updated_at",
            _ => throw new DomainException(SysErrorCode.SYS_VALIDATION, "Unsupported sort field"),
        };
        var direction = parts.Length == 1 ? "asc" : parts[1].ToLowerInvariant();
        if (parts.Length > 2 || direction is not ("asc" or "desc"))
            throw new DomainException(SysErrorCode.SYS_VALIDATION, "Sort must be field,asc or field,desc");
        return $"{column} {direction}, id {direction}";
    }
}

public sealed class CustomerReadRepository(DbSession session)
{
    public async Task<PageResponse<CustomerListItem>> ListAsync(CustomerSearch search, Guid? department, CancellationToken ct)
    {
        search.Validate();
        var conditions = new List<string>();
        var parameters = new DynamicParameters(new { department, status = search.Status, size = search.Size,
            offset = (long)search.Page * search.Size });
        if (department is not null) conditions.Add("owner_department_id = @department");
        if (search.Status is not null) conditions.Add("status = @status");
        if (!string.IsNullOrWhiteSpace(search.Q))
        {
            // Literal substring search: user '%' and '_' are not SQL wildcards.
            var q = search.Q.Trim();
            parameters.Add("q", "%" + Escape(q) + "%");
            var tax = string.Concat(q.Where(c => !char.IsWhiteSpace(c) && c != '.'));
            parameters.Add("tax", "%" + Escape(tax.Length == 0 ? q : tax) + "%");
            conditions.Add("(name ILIKE @q OR code ILIKE @q OR tax_code ILIKE @tax)");
        }
        var where = conditions.Count == 0 ? "" : " WHERE " + string.Join(" AND ", conditions);
        var connection = await session.OpenAsync(ct);
        // Consistent count and page, also when a writer commits between the two SELECTs.
        await using var tx = session.InTransaction ? null : await connection.BeginTransactionAsync(
            System.Data.IsolationLevel.RepeatableRead, ct);
        var transaction = session.Transaction ?? tx;
        var total = await connection.ExecuteScalarAsync<long>(new CommandDefinition(
            "SELECT count(*) FROM customer.customer" + where, parameters, transaction, cancellationToken: ct));
        var items = (await connection.QueryAsync<CustomerListItem>(new CommandDefinition(
            "SELECT id, code, name, tax_code AS TaxCode, address, status, owner_department_id AS OwnerDepartmentId, "
            + "version, created_at AS CreatedAt, updated_at AS UpdatedAt "
            + "FROM customer.customer" + where + " ORDER BY " + search.OrderBy() + " LIMIT @size OFFSET @offset",
            parameters, transaction, cancellationToken: ct))).ToList();
        if (tx is not null) await tx.CommitAsync(ct);
        return new(items, total, search.Page, search.Size);
    }

    public async Task<CustomerSnapshot?> FindAsync(Guid id, Guid? department, CancellationToken ct)
    {
        var connection = await session.OpenAsync(ct);
        var row = await connection.QuerySingleOrDefaultAsync<CustomerRow>(new CommandDefinition(
            "SELECT id, code, name, tax_code AS TaxCode, address, representative, contacts, status, status_reason AS StatusReason, "
            + "owner_department_id AS OwnerDepartmentId, version, created_at AS CreatedAt, created_by AS CreatedBy, "
            + "updated_at AS UpdatedAt, updated_by AS UpdatedBy FROM customer.customer WHERE id = @id"
            + (department is null ? "" : " AND owner_department_id = @department"),
            new { id, department }, session.Transaction, cancellationToken: ct));
        return row?.Snapshot();
    }

    public async Task<bool> TaxCodeExistsAsync(string taxCode, CancellationToken ct)
    {
        var connection = await session.OpenAsync(ct);
        return await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS (SELECT 1 FROM customer.customer WHERE tax_code = @taxCode)", new { taxCode },
            session.Transaction, cancellationToken: ct));
    }

    public async Task<IReadOnlyDictionary<Guid, CustomerSummary>> SummariesAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var keys = ids.Distinct().ToArray();
        if (keys.Length == 0) return new Dictionary<Guid, CustomerSummary>();
        var connection = await session.OpenAsync(ct);
        var rows = await connection.QueryAsync<CustomerSummary>(new CommandDefinition(
            "SELECT id, code, name, tax_code AS TaxCode, status, owner_department_id AS OwnerDepartmentId, address, "
            + "representative->>'fullName' AS RepresentativeName, representative->>'position' AS RepresentativePosition "
            + "FROM customer.customer WHERE id = ANY(@keys)",
            new { keys }, session.Transaction, cancellationToken: ct));
        return rows.ToDictionary(c => c.Id);
    }

    public async Task EnsureActiveWithLockAsync(Guid id, CancellationToken ct)
    {
        var connection = await session.OpenAsync(ct);
        var status = await connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition(
            "SELECT status FROM customer.customer WHERE id = @id FOR SHARE", new { id }, session.Transaction,
            cancellationToken: ct));
        if (status is null) throw new DomainException(CustomerError.CUS_NOT_FOUND);
        if (status != "ACTIVE") throw new DomainException(CustomerError.CUS_SUSPENDED);
    }

    private static string Escape(string value) => value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    private sealed class CustomerRow
    {
        public Guid Id { get; set; }
        public string Code { get; set; } = "";
        public string Name { get; set; } = "";
        public string TaxCode { get; set; } = "";
        public string? Address { get; set; }
        public string Representative { get; set; } = "{}";
        public string Contacts { get; set; } = "[]";
        public string Status { get; set; } = "";
        public string? StatusReason { get; set; }
        public Guid OwnerDepartmentId { get; set; }
        public long Version { get; set; }
        public Instant CreatedAt { get; set; }
        public Guid CreatedBy { get; set; }
        public Instant UpdatedAt { get; set; }
        public Guid UpdatedBy { get; set; }
        public CustomerSnapshot Snapshot() => new(Id, Code, Name, TaxCode, Address,
            JsonSerializer.Deserialize<CustomerRepresentative>(Representative, JsonConfig.Options)!,
            JsonSerializer.Deserialize<IReadOnlyList<CustomerContact>>(Contacts, JsonConfig.Options)!,
            Status, StatusReason, OwnerDepartmentId, Version, CreatedAt, CreatedBy, UpdatedAt, UpdatedBy);
    }
}
