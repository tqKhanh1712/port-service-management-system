using NodaTime;
using PortFlow.Contract.Api;
using PortFlow.Shared.Domain;

namespace PortFlow.Volume;

/// <summary>Contract evidence used by manual, API and import volume writes.</summary>
public sealed class VolumeContractRecords(PortFlow.Contract.Api.IContractQuery contracts)
{
    public async Task<EligibleVolumeRecords> LoadAsync(VolumePeriod period, CancellationToken ct)
    {
        var from = LocalDate.FromDateOnly(period.PeriodFrom);
        var to = LocalDate.FromDateOnly(period.PeriodTo);
        var active = await contracts.GetEffectivePeriodsAsync(period.ContractId, new(from, to), ct);
        var services = active.Count == 0 ? [] :
            await contracts.GetServicesAtAsync(period.ContractId, active[^1].ToInclusive, ct);
        return new(active, services);
    }
}

public sealed class EligibleVolumeRecords(
    IReadOnlyList<DateRange> periods, IReadOnlyList<ContractServiceDto> services)
{
    private readonly IReadOnlyDictionary<string, ContractServiceDto> _services =
        services.ToDictionary(s => s.ServiceCode, StringComparer.Ordinal);

    public bool HasActiveDates => periods.Count > 0;

    public bool DateIsActive(DateOnly date) => periods.Any(p => p.Contains(LocalDate.FromDateOnly(date)));

    public bool ServiceApplies(string code, DateOnly date) =>
        _services.TryGetValue(code, out var service) &&
        (service.ValidFrom is null || service.ValidFrom <= LocalDate.FromDateOnly(date));

    public void Require(DateOnly date, string code)
    {
        if (!DateIsActive(date))
            throw VolumeErrors.Exception(VolumeErrors.DateOutOfPeriod, "Ngày ghi nhận nằm ngoài đoạn hiệu lực của hợp đồng trong kỳ.");
        if (!ServiceApplies(code, date))
            throw VolumeErrors.Exception(VolumeErrors.UnknownService, "Dịch vụ chưa thuộc hợp đồng vào ngày ghi nhận.");
    }
}
