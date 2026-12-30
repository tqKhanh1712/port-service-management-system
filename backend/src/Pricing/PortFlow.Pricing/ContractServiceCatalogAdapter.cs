using Dapper;

using PortFlow.Contract.Api;
using PortFlow.Shared.Persistence;
namespace PortFlow.Pricing;
/// <summary>Only the read port required by F04; F05 owns full catalog/pricing behavior.</summary>
public sealed class ContractServiceCatalogAdapter(DbSession session) : IContractServiceCatalog
{
    public async Task<IReadOnlySet<string>> UnknownOrInactiveAsync(IReadOnlyCollection<string> codes, CancellationToken ct = default) { if (codes.Count == 0) return new HashSet<string>(); var active = await (await session.OpenAsync(ct)).QueryAsync<string>(new CommandDefinition("SELECT code FROM pricing.service WHERE active AND code=ANY(@codes)", new { codes = codes.ToArray() }, session.Transaction, cancellationToken: ct)); return codes.Except(active).ToHashSet(); }
    public async Task<IReadOnlyDictionary<string, string>> NamesOfAsync(IReadOnlyCollection<string> codes, CancellationToken ct = default) { if (codes.Count == 0) return new Dictionary<string, string>(); var rows = await (await session.OpenAsync(ct)).QueryAsync<CatalogName>(new CommandDefinition("SELECT code,name FROM pricing.service WHERE code=ANY(@codes)", new { codes = codes.ToArray() }, session.Transaction, cancellationToken: ct)); return rows.ToDictionary(r => r.Code, r => r.Name); }
    private sealed record CatalogName(string Code, string Name);
}