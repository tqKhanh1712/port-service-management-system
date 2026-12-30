using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using PortFlow.Shared.Persistence;

namespace PortFlow.Volume;

public static class VolumeModule
{
    public static WebApplicationBuilder AddPortFlowVolume(this WebApplicationBuilder builder)
    {
        builder.Services.AddPortFlowDbContext<VolumeDbContext>();
        builder.Services.AddScoped<VolumeContractRecords>();
        builder.Services.AddScoped<VolumeService>();
        builder.Services.AddScoped<VolumeExtendedService>();
        builder.Services.AddScoped<VolumeImportService>();
        builder.Services.AddScoped<IVolumeQuery>(sp => sp.GetRequiredService<VolumeExtendedService>());
        builder.Services.AddScoped<IVolumePeriodGuard>(sp => sp.GetRequiredService<VolumeService>());
        builder.Services.AddScoped<IServiceCatalogQuery, ServiceCatalogQuery>();
        builder.Services.AddScoped<IContractQuery, ContractQuery>();
        builder.Services.AddSingleton<IConstraintErrorMapping, VolumeConstraintErrorMapping>();
        return builder;
    }
}

internal sealed class VolumeConstraintErrorMapping : IConstraintErrorMapping
{
    public IReadOnlyDictionary<string, PortFlow.Shared.Domain.IErrorCode> Mappings { get; } = new Dictionary<string, PortFlow.Shared.Domain.IErrorCode>
    {
        ["ex_volume_period_overlap"] = VolumeErrors.PeriodOverlap,
        ["uq_volume_period"] = VolumeErrors.PeriodOverlap,
        ["uq_volume_reference"] = VolumeErrors.DuplicateReference,
        ["uq_import_batch_period_sha"] = VolumeErrors.ImportDuplicateFile,
        ["uq_billing_hold_active"] = VolumeErrors.PeriodChanged,
        ["ck_volume_record_import_source"] = VolumeErrors.RecordInvalid,
    };
}
