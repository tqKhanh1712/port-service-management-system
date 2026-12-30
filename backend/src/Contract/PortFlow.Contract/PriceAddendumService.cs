using System.Net;
using System.Text.Json;

using Dapper;

using PortFlow.Contract.Api;
using PortFlow.Shared.Config;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Time;

namespace PortFlow.Contract;

internal sealed class PriceAddendumService(
    DbSession session,
    ITransactionRunner tx,
    IBusinessClock clock,
    IContractLifecycleService lifecycle) : IPriceAddendumQuery
{
    private const string Select = @"
        SELECT a.id, a.contract_id AS ContractId, a.number, a.effective_from AS EffectiveFrom,
               a.status, a.changes::text AS ChangesJson, c.owner_department_id AS OwnerDepartmentId
        FROM contract.addendum a
        JOIN contract.contract c ON c.id = a.contract_id
        WHERE a.type = 'PRICE_CHANGE'";

    public async Task<IReadOnlyList<PriceAddendum>> ForContractAsync(Guid contractId, CancellationToken ct = default)
    {
        var conn = await session.OpenAsync(ct);
        var rows = (await conn.QueryAsync<PriceAddendum>(new CommandDefinition(
            $"{Select} AND a.contract_id = @contractId ORDER BY a.effective_from, a.seq",
            new { contractId },
            session.Transaction,
            cancellationToken: ct))).ToList();
        rows.ForEach(Decode);
        return rows;
    }

    public async Task<PriceAddendum?> FindAsync(Guid id, CancellationToken ct = default)
    {
        var conn = await session.OpenAsync(ct);
        var row = await conn.QuerySingleOrDefaultAsync<PriceAddendum>(new CommandDefinition(
            $"{Select} AND a.id = @id",
            new { id },
            session.Transaction,
            cancellationToken: ct));
        if (row is not null)
            Decode(row);
        return row;
    }

    public Task ApplyAsync(Guid id, CancellationToken ct = default) =>
        tx.ExecuteAsync(async token =>
        {
            var conn = await session.OpenAsync(token);
            var state = await conn.QuerySingleOrDefaultAsync<string>(new CommandDefinition(
                "SELECT status FROM contract.addendum WHERE id = @id AND type = 'PRICE_CHANGE' FOR UPDATE",
                new { id },
                session.Transaction,
                cancellationToken: token));
            if (state == "APPLIED")
                return;

            var row = await FindAsync(id, token)
                ?? throw new DomainException(SysErrorCode.SYS_NOT_FOUND, "Không tìm thấy phụ lục đổi giá.");

            if (state != "APPROVED" || row.EffectiveFrom > clock.Today())
            {
                throw new DomainException(
                    new ErrorCode("PRC_ADDENDUM_NOT_EFFECTIVE", HttpStatusCode.Conflict, "Phụ lục phải đã duyệt và đến ngày hiệu lực."));
            }

            // All entry points use the F04 lifecycle, including artifact/config/parent/order checks.
            await lifecycle.ApplyAddendumAsync(id, clock.Today(), token);
        }, ct);

    private static void Decode(PriceAddendum row)
    {
        using var json = JsonDocument.Parse(row.ChangesJson);
        if (json.RootElement.TryGetProperty("lines", out var lines))
            row.Lines = lines.Deserialize<List<AddendumPriceChange>>(JsonConfig.Options) ?? [];
    }
}
