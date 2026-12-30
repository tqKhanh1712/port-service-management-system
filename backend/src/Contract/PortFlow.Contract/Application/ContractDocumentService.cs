using System.Globalization;
using System.Text.Json;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

using NodaTime;
using NodaTime.Text;

using PortFlow.Contract.Domain;
using PortFlow.Contract.Infrastructure;
using PortFlow.Contract.Infrastructure.Pdf;
using PortFlow.Customer.Api;
using PortFlow.ESign.Api;
using PortFlow.Shared.Attachment;
using PortFlow.Shared.Config;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Security;

using ContractEntity = PortFlow.Contract.Domain.Contract;

namespace PortFlow.Contract.Application;

public sealed class ContractDocumentService(ContractAccess access, ICustomerQuery customers, ServiceCodeChecker services, IPdfDocumentWriter writer, IConfiguration config, ContractDbContext db, ITransactionRunner tx, IAttachmentService attachments, ContractTimeline timeline)
{
    private const int SnapshotVersion = 2;
    private const string RendererVersion = "portflow-pdf-v1";
    private string Company(string key, string fallback) => config["Portflow:Company:" + key] ?? fallback;
    private static bool Final(ContractStatus s) => s is ContractStatus.APPROVED or ContractStatus.ACTIVE or ContractStatus.EXPIRED or ContractStatus.CANCELLED;
    private static bool Final(AddendumStatus s) => s is AddendumStatus.APPROVED or AddendumStatus.APPLIED or AddendumStatus.CANCELLED;

    public async Task<RenderedDocument> PreviewContractAsync(ICurrentUser user, Guid id, CancellationToken ct = default)
    {
        var c = await access.ContractAsync(user, id, ct);
        var original = await FindAsync("CONTRACT", id, c.Revision, ct);
        if (original is not null) return original.Read();
        if (Final(c.Status) || c.ApprovedAt is not null) throw Missing("CONTRACT", c.Revision);
        return Draft(await BuildContractSnapshot(c, true, c.UpdatedAt, ct), c.Number + ".pdf");
    }

    public async Task<RenderedDocument> PreviewAddendumAsync(ICurrentUser user, Guid id, CancellationToken ct = default)
    {
        var a = await access.AddendumAsync(user, id, ct);
        var original = await FindAsync("ADDENDUM", id, a.Revision, ct);
        if (original is not null) return original.Read();
        if (Final(a.Status)) throw Missing("ADDENDUM", a.Revision);
        return Draft(await BuildAddendumSnapshot(a, await access.ContractAsync(user, a.ContractId, ct), true, a.UpdatedAt, ct), a.Number + ".pdf");
    }

    public async Task<RenderedDocument> FinalContractAsync(Guid id, CancellationToken ct = default)
    {
        var c = await access.ContractAsync(null, id, ct);
        return (await FindAsync("CONTRACT", id, c.Revision, ct) ?? throw Missing("CONTRACT", c.Revision)).Read();
    }

    public async Task<RenderedDocument> FinalAddendumAsync(Guid id, CancellationToken ct = default)
    {
        var a = await access.AddendumAsync(null, id, ct);
        return (await FindAsync("ADDENDUM", id, a.Revision, ct) ?? throw Missing("ADDENDUM", a.Revision)).Read();
    }

    internal async Task FreezeContractAsync(ContractEntity c, Instant approvedAt, CancellationToken ct)
    {
        tx.RequireTransaction();
        var captured = await BuildContractSnapshot(c, false, approvedAt, ct);
        var version = await db.Versions.AsNoTracking().SingleOrDefaultAsync(v => v.ContractId == c.Id && v.Revision == c.Revision, ct)
            ?? throw ContractTimeline.Missing("Submitted revision snapshot is missing");
        using var submitted = JsonDocument.Parse(version.SnapshotJson);
        if (!submitted.RootElement.TryGetProperty("submitConfig", out var config)) throw ContractTimeline.Missing("Submitted configuration snapshot is missing; request revision and resubmit");
        await StoreAsync(captured with { SubmitConfigSnapshot = config.GetRawText() }, c.Number + ".pdf", ct);
    }

    internal async Task FreezeAddendumAsync(Addendum a, ContractEntity c, Instant approvedAt, CancellationToken ct)
    {
        tx.RequireTransaction();
        var projected = await timeline.ForDocumentAsync(a, c, ct);
        await StoreAsync(await BuildAddendumSnapshot(a, projected, false, approvedAt, ct), a.Number + ".pdf", ct);
    }

    private async Task StoreAsync(ApprovedDocumentSnapshot snapshot, string fileName, CancellationToken ct)
    {
        // Render exactly the captured model. Never read mutable dependencies again after capture.
        var pdf = writer.Write(snapshot.Model);
        db.ApprovedDocuments.Add(ApprovedDocument.Create(snapshot.DocumentType, snapshot.DocumentId, snapshot.Revision,
            JsonSerializer.Serialize(snapshot, JsonConfig.Options), SnapshotVersion, RendererVersion, fileName, pdf, snapshot.ApprovedAt));
        await db.SaveChangesAsync(ct); // Enlisted in the existing workflow transaction; no independent commit.
    }

    private RenderedDocument Draft(ApprovedDocumentSnapshot snapshot, string fileName) =>
        new(fileName, RenderedDocument.PDF, writer.Write(snapshot.Model), true);

    private Task<ApprovedDocument?> FindAsync(string type, Guid id, int revision, CancellationToken ct) =>
        db.ApprovedDocuments.AsNoTracking().SingleOrDefaultAsync(d => d.DocumentType == type && d.DocumentId == id && d.Revision == revision, ct);

    private static DomainException Missing(string type, int revision) => new(
        type == "CONTRACT" ? ContractErrorCode.CTR_INVALID_STATE : AddendumErrorCode.ADD_INVALID_STATE,
        $"Approved original is unavailable for {type} revision {revision}; it will not be reconstructed from current data");

    private async Task<ApprovedDocumentSnapshot> BuildContractSnapshot(ContractEntity c, bool draft, Instant issuedAt, CancellationToken ct)
    {
        var customer = await customers.GetSummaryAsync(c.CustomerId, ct);
        var names = await services.NamesOfAsync(c.Services.Select(s => s.ServiceCode).ToList(), ct);
        List<Section> sections = [new("Điều 1. Đối tượng hợp đồng", [$"Bên A đồng ý cung cấp và Bên B đồng ý sử dụng các dịch vụ cảng theo nội dung: {c.Title}."]), new("Điều 2. Danh mục dịch vụ", ["Đơn giá áp dụng theo bảng giá hợp đồng/khách hàng được phê duyệt trên hệ thống PortFlow."], new(["STT", "Mã dịch vụ", "Tên dịch vụ", "Loại", "Áp dụng từ"], c.Services.Select((s, i) => (IReadOnlyList<string>)new[] { (i + 1).ToString(), s.ServiceCode, names.GetValueOrDefault(s.ServiceCode) ?? "", s.Mandatory ? "Bắt buộc" : "Tùy chọn", s.ValidFrom is null ? "Từ ngày hiệu lực" : Date(s.ValidFrom.Value) }).ToList(), [6, 20, 40, 14, 20])), new("Điều 3. Giá trị hợp đồng", ["Giá trị ước tính: " + Money(c.Value, c.Currency) + "."]), new("Điều 4. Điều khoản thanh toán", Payment(c.PaymentTerms)), new("Điều 5. Thời hạn hợp đồng", [$"Hợp đồng có hiệu lực từ ngày {Date(c.EffectiveFrom)} đến hết ngày {Date(c.EffectiveTo)}."])];
        if (!string.IsNullOrWhiteSpace(c.ServiceTerms))
            sections.Add(new("Điều 6. Điều khoản dịch vụ", c.ServiceTerms.Split('\n').Select(s => s.Trim()).Where(s => s.Length > 0).ToList()));
        sections.Add(new("Điều khoản chung", ["Hai bên cam kết thực hiện đúng các điều khoản đã thỏa thuận. Mọi sửa đổi, bổ sung phải được lập thành phụ lục hợp đồng.", "Hợp đồng được lập thành văn bản điện tử, có giá trị pháp lý như nhau đối với mỗi bên."]));
        var model = new PdfDocumentModel("HỢP ĐỒNG DỊCH VỤ CẢNG", c.Number, [$"Phiên bản {c.Revision}"], Parties(customer), sections, Signatures(customer), $"PortFlow · {c.Number} · phiên bản {c.Revision}", draft, issuedAt);
        return new(SnapshotVersion, "CONTRACT", c.Id, c.Revision, issuedAt, ContractSnapshot(c, names), customer, null,
            await AttachmentSnapshots("CONTRACT", c.Id, ct), model);
    }

    private async Task<ApprovedDocumentSnapshot> BuildAddendumSnapshot(Addendum a, ContractEntity c, bool draft, Instant issuedAt, CancellationToken ct)
    {
        var customer = await customers.GetSummaryAsync(c.CustomerId, ct);
        var changes = await ChangesSection(a.Changes, c, ct);
        var sections = new List<Section>
        {
            new("Căn cứ", [$"Căn cứ Hợp đồng dịch vụ cảng số {c.Number} ({c.Title}) giữa hai bên.", "Hai bên thống nhất ký phụ lục với nội dung sau:"]),
            changes,
            new("Điều khoản thi hành", [$"Phụ lục có hiệu lực từ ngày {Date(a.EffectiveFrom)} và là một phần không tách rời của hợp đồng {c.Number}.", "Các điều khoản khác của hợp đồng không được sửa đổi tại phụ lục này giữ nguyên hiệu lực."])
        };
        var type = a.Type switch
        {
            AddendumType.EXTENSION => "Gia hạn hợp đồng",
            AddendumType.PAYMENT_TERMS => "Điều chỉnh điều khoản thanh toán",
            AddendumType.PRICE_CHANGE => "Điều chỉnh đơn giá",
            _ => "Bổ sung dịch vụ"
        };
        var model = new PdfDocumentModel("PHỤ LỤC HỢP ĐỒNG", a.Number, ["Thuộc hợp đồng " + c.Number, type], Parties(customer), sections, Signatures(customer), $"PortFlow · {a.Number} · lần sửa {a.Revision}", draft, issuedAt);
        var names = await services.NamesOfAsync(c.Services.Select(s => s.ServiceCode).ToList(), ct);
        var extension = a.Changes as Extension;
        return new(SnapshotVersion, "ADDENDUM", a.Id, a.Revision, issuedAt, ContractSnapshot(c, names), customer,
            new(a.Number, a.Type, a.EffectiveFrom, a.Changes, extension is null ? null : c.EffectiveTo, extension?.NewEffectiveTo),
            await AttachmentSnapshots("ADDENDUM", a.Id, ct), model, a.SubmitConfigSnapshot);
    }

    private static ContractPrintSnapshot ContractSnapshot(ContractEntity c, IReadOnlyDictionary<string, string> names) =>
        new(c.Id, c.Number, c.CustomerId, c.Title, c.EffectiveFrom, c.EffectiveTo, c.Value, c.Currency, c.PaymentTerms, c.ServiceTerms,
            c.Services.Select(s => new ServicePrintSnapshot(s.ServiceCode, names.GetValueOrDefault(s.ServiceCode) ?? "", s.Mandatory, s.ValidFrom, s.SourceAddendumId)).ToList());

    private async Task<IReadOnlyList<AttachmentPrintSnapshot>> AttachmentSnapshots(string type, Guid id, CancellationToken ct) =>
        (await attachments.ListAsync(type, id, ct)).Select(a => new AttachmentPrintSnapshot(a.Id, a.FileName, a.ContentType, a.Sha256, a.Size)).ToList();

    private async Task<Section> ChangesSection(AddendumChanges changes, ContractEntity c, CancellationToken ct)
    {
        const string h = "Điều 1. Nội dung điều chỉnh";
        switch (changes)
        {
            case Extension e:
                return new(h, [$"Gia hạn thời hạn hợp đồng từ {Date(c.EffectiveTo)} đến hết ngày {Date(e.NewEffectiveTo!.Value)}."]);
            case PaymentTermsChange p:
                return new(h, Payment(p.ToTerms()));
            case PriceChange p:
                var names = await services.NamesOfAsync(p.Lines!.Select(l => l.ServiceCode).ToList(), ct);
                return new(h, ["Điều chỉnh đơn giá các dịch vụ sau:"], new(["STT", "Mã dịch vụ", "Tên dịch vụ", "Đơn giá mới"], p.Lines!.Select((l, i) => (IReadOnlyList<string>)new[] { (i + 1).ToString(), l.ServiceCode, names.GetValueOrDefault(l.ServiceCode) ?? "", Money(l.UnitPrice!.Value, l.Currency) }).ToList(), [6, 22, 44, 28]));
            case ServiceAddition s:
                var serviceNames = await services.NamesOfAsync(s.Services!.Select(l => l.ServiceCode).ToList(), ct);
                return new(h, ["Bổ sung các dịch vụ sau vào danh mục dịch vụ của hợp đồng:"], new(["STT", "Mã dịch vụ", "Tên dịch vụ", "Loại"], s.Services!.Select((l, i) => (IReadOnlyList<string>)new[] { (i + 1).ToString(), l.ServiceCode, serviceNames.GetValueOrDefault(l.ServiceCode) ?? "", l.Mandatory ? "Bắt buộc" : "Tùy chọn" }).ToList(), [6, 22, 52, 20]));
            default:
                throw new InvalidOperationException();
        }
    }

    private IReadOnlyList<Party> Parties(CustomerSummary? c) => [new("BÊN A (Bên cung cấp dịch vụ)", [new("Tên đơn vị", Company("Name", "Công ty Cổ phần Cảng PortFlow")), new("Mã số thuế", Company("TaxCode", "0300000000")), new("Địa chỉ", Company("Address", "Số 1 Đường Cảng, Phường Tân Thuận, TP. Hồ Chí Minh")), new("Người đại diện", Company("Representative", "Võ Thị Giang")), new("Chức vụ", Company("Position", "Tổng Giám đốc"))]), new("BÊN B (Khách hàng)", c is null ? [new("Tên đơn vị", null)] : [new("Tên đơn vị", c.Name), new("Mã khách hàng", c.Code), new("Mã số thuế", c.TaxCode), new("Địa chỉ", c.Address), new("Người đại diện", c.RepresentativeName), new("Chức vụ", c.RepresentativePosition)])];
    // Bố cục 2 cột chuẩn hợp đồng thương mại Việt Nam: Trái = Đại diện Khách hàng (Bên B) | Phải = Ban Giám đốc Cảng (Bên A)
    private IReadOnlyList<Signature> Signatures(CustomerSummary? c) =>
    [
        new("ĐẠI DIỆN KHÁCH HÀNG (BÊN B)", c?.RepresentativeName, c?.RepresentativePosition ?? "Đại diện hợp pháp"),
        new("BAN GIÁM ĐỐC (BÊN A)", null, Company("Position", "Tổng Giám đốc")),
    ];
    private static IReadOnlyList<string> Payment(PaymentTerms p)
    {
        var method = p.Method switch
        {
            "BANK_TRANSFER" => "Chuyển khoản",
            "CASH" => "Tiền mặt",
            "OFFSET" => "Cấn trừ",
            _ => p.Method
        };
        var result = new List<string>
        {
            $"Thời hạn thanh toán: {p.PaymentDays} ngày kể từ ngày phát hành hóa đơn.",
            $"Phương thức thanh toán: {method}."};
        if (!string.IsNullOrWhiteSpace(p.Note))
            result.Add("Ghi chú: " + p.Note);
        return result;
    }

    private static string Date(LocalDate d) => LocalDatePattern.CreateWithInvariantCulture("dd/MM/yyyy").Format(d);
    private static string Money(decimal v, string currency) => v.ToString("#,##0.##", CultureInfo.GetCultureInfo("vi-VN")) + " " + currency;
}

public sealed class ContractPdfRenderer(ContractDocumentService documents) : IDocumentRenderer
{
    public string DocumentType => "CONTRACT";

    public Task<RenderedDocument> RenderAsync(Guid id, CancellationToken ct = default) => documents.FinalContractAsync(id, ct);
}

public sealed class AddendumPdfRenderer(ContractDocumentService documents) : IDocumentRenderer
{
    public string DocumentType => "ADDENDUM";

    public Task<RenderedDocument> RenderAsync(Guid id, CancellationToken ct = default) => documents.FinalAddendumAsync(id, ct);
}