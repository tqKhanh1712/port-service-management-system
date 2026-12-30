using PortFlow.Contract.Api;

namespace PortFlow.Contract.Application;
public sealed class ServiceCodeChecker(IContractServiceCatalog catalog)
{
    public Task<IReadOnlySet<string>> UnknownOrInactiveAsync(IReadOnlyCollection<string> codes, CancellationToken ct = default) => codes.Count > 0 ? catalog.UnknownOrInactiveAsync(codes, ct) : Task.FromResult<IReadOnlySet<string>>(new HashSet<string>());
    public Task<IReadOnlyDictionary<string, string>> NamesOfAsync(IReadOnlyCollection<string> codes, CancellationToken ct = default) => codes.Count > 0 ? catalog.NamesOfAsync(codes, ct) : Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
}
