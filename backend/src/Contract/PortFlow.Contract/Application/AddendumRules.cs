using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using NodaTime;

using PortFlow.Contract.Domain;
using PortFlow.Contract.Infrastructure;
using PortFlow.Identity.Api;
using PortFlow.Shared.Domain;

using ContractEntity = PortFlow.Contract.Domain.Contract;
namespace PortFlow.Contract.Application;

public sealed class AddendumRules(ContractDbContext db, ServiceCodeChecker codes, ExtensionPolicy policy, IDocumentTypeQuery types, IServiceProvider services)
{
    internal async Task ValidateAsync(ContractEntity c, Guid? id, AddendumChanges changes, LocalDate from, LocalDate today, bool reserve, CancellationToken ct)
    {
        changes.Validate();
        c.EnsureCanAddAddendum(changes.Type, from, today, policy);
        if (from < today) throw new DomainException(AddendumErrorCode.ADD_INVALID_CHANGES, "Ngày hiệu lực phụ lục không được trước ngày hiện tại.");
        if (reserve)
        {
            var type = await types.GetAsync("ADDENDUM", ct);
            if (!type.Active) throw new DomainException(AddendumErrorCode.ADD_INVALID_STATE, "Loại hồ sơ phụ lục hiện đang tạm ngừng hoạt động.");
            if (await db.Addenda.AnyAsync(a => a.ContractId == c.Id && a.Id != id && (a.Status == AddendumStatus.APPROVED || a.Status == AddendumStatus.APPLIED) && a.EffectiveFrom > from, ct))
                throw new DomainException(AddendumErrorCode.ADD_INVALID_STATE, "Đã có phụ lục được duyệt với ngày hiệu lực muộn hơn. Hãy chọn lại ngày.");
            if (await db.Addenda.AnyAsync(a => a.ContractId == c.Id && a.Id != id && a.Type == changes.Type && a.EffectiveFrom == from && a.Status != AddendumStatus.DRAFT && a.Status != AddendumStatus.REJECTED && a.Status != AddendumStatus.CANCELLED, ct))
                throw new DomainException(AddendumErrorCode.ADD_INVALID_STATE, "Đã có phụ lục cùng loại giữ chỗ ngày hiệu lực này. Hãy chọn ngày khác.");
            if (changes is Extension && await db.Addenda.AnyAsync(a => a.ContractId == c.Id && a.Id != id && a.Type == AddendumType.EXTENSION && (a.Status == AddendumStatus.SUBMITTED || a.Status == AddendumStatus.UNDER_REVIEW || a.Status == AddendumStatus.REVISION_REQUESTED || a.Status == AddendumStatus.APPROVED), ct))
                throw new DomainException(AddendumErrorCode.ADD_EXTENSION_PENDING);
        }
        switch (changes)
        {
            case Extension e:
                if (e.NewEffectiveTo <= c.EffectiveTo || e.NewEffectiveTo < from || e.NewEffectiveTo < today || c.EffectiveTo >= today && from > c.EffectiveTo.PlusDays(1))
                    throw new DomainException(AddendumErrorCode.ADD_INVALID_CHANGES, "Kiểm tra ngày kết thúc mới và mốc bắt đầu gia hạn.");
                if (!await db.ActivePeriods.AnyAsync(p => p.ContractId == c.Id, ct)) throw new DomainException(AddendumErrorCode.ADD_CONTRACT_NOT_ELIGIBLE, "Hợp đồng chưa có lịch sử hiệu lực đã xác minh để gia hạn.");
                break;
            case ServiceAddition s:
                var unknown = await codes.UnknownOrInactiveAsync(s.Services!.Select(x => x.ServiceCode).ToList(), ct);
                if (unknown.Count > 0) throw new DomainException(ContractErrorCode.CTR_UNKNOWN_SERVICE, string.Join(", ", unknown));
                var pending = await PendingServices(c.Id, id, from, ct);
                if (s.Services!.Any(x => c.HasService(x.ServiceCode) || pending.Contains(x.ServiceCode))) throw new DomainException(AddendumErrorCode.ADD_INVALID_CHANGES, "Dịch vụ đã có trong hợp đồng hoặc đã được duyệt ở phụ lục khác.");
                break;
            case PriceChange p:
                var futureServices = await PendingServices(c.Id, id, from, ct);
                if (p.Lines!.Any(x => x.Currency != c.Currency || !c.Services.Any(s => s.ServiceCode == x.ServiceCode && (s.ValidFrom == null || s.ValidFrom <= from)) && !futureServices.Contains(x.ServiceCode)))
                    throw new DomainException(AddendumErrorCode.ADD_INVALID_CHANGES, "Kiểm tra tiền tệ và dịch vụ được áp dụng tại ngày hiệu lực.");
                if (reserve)
                {
                    var preflight = services.GetService<IPriceChangePreflight>() ?? throw new DomainException(AddendumErrorCode.ADD_INVALID_STATE, "Chưa cấu hình kiểm tra bảng giá F05 để gửi duyệt phụ lục.");
                    await preflight.ValidateAsync(c.Id, id, p, from, ct);
                }
                break;
        }
    }
    private async Task<HashSet<string>> PendingServices(Guid contract, Guid? exclude, LocalDate day, CancellationToken ct)
    {
        var additions = await db.Addenda.AsNoTracking().Where(a => a.ContractId == contract && a.Id != exclude && a.Type == AddendumType.SERVICE_ADDITION && a.Status == AddendumStatus.APPROVED && a.EffectiveFrom <= day).ToListAsync(ct);
        return additions.SelectMany(a => ((ServiceAddition)a.Changes).Services!).Select(s => s.ServiceCode).ToHashSet(StringComparer.Ordinal);
    }
}
