using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using PortFlow.Billing.Api;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Persistence;
using PortFlow.Workflow.Api;
using PortFlow.ESign.Api;
using PortFlow.Identity.Api;
using PortFlow.Shared.Security;
using PortFlow.Shared.Events;
using PortFlow.Shared.Outbox;
using PortFlow.Notification.Infrastructure;
using PortFlow.Notification.Events;
using PortFlow.Shared.Time;
using PortFlow.Shared.Documents;
using PdfSharp.Pdf;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using System.Globalization;

namespace PortFlow.Billing;

public static class BillingModule
{
    public static WebApplicationBuilder AddPortFlowBilling(this WebApplicationBuilder builder)
    {
        builder.Services.AddScoped<BillingStore>();
        builder.Services.AddScoped<BillingService>();
        builder.Services.AddScoped<IPaymentSheetQuery, BillingCustomerQuery>();
        builder.Services.AddScoped<IApprovableDocumentHandler, BillingApprovalHandler>();
        builder.Services.AddScoped<ISignableDocumentHandler, BillingSigningHandler>();
        builder.Services.AddScoped<IDocumentRenderer, BillingDocumentRenderer>();
        builder.Services.AddScoped<BillingDocumentRenderer>();
        builder.Services.AddDomainEventListener<SigningCompleted, BillingNotifications<SigningCompleted>>();
        builder.Services.AddDomainEventListener<SigningFailed, BillingNotifications<SigningFailed>>();
        builder.Services.AddDomainEventListener<BillingIssued, BillingNotifications<BillingIssued>>();
        builder.Services.AddSingleton<IConstraintErrorMapping, BillingConstraintMapping>();
        builder.Services.AddControllers().AddApplicationPart(typeof(BillingModule).Assembly);
        return builder;
    }
}

internal sealed class BillingApprovalHandler(BillingService billing, BillingStore store) : IApprovableDocumentHandler
{
    public string DocumentType => "PAYMENT_SHEET";
    public Task OnStepStartedAsync(Guid id, int order, CancellationToken ct) => billing.WorkflowAsync(id, "UNDER_REVIEW", null, null, ct);
    public Task OnApprovedAsync(Guid id, ApprovalOutcome outcome, CancellationToken ct) => billing.WorkflowAsync(id, "APPROVED", outcome, null, ct);
    public Task OnRejectedAsync(Guid id, string? comment, CancellationToken ct) => billing.WorkflowAsync(id, "REJECTED", null, comment, ct);
    public Task OnRevisionRequestedAsync(Guid id, string? comment, CancellationToken ct) => billing.WorkflowAsync(id, "REVISION", null, comment, ct);
    public async Task<DocumentSummary> SummarizeAsync(Guid id, CancellationToken ct)
    {
        var sheet = await store.FindAsync(id, ct) ?? throw new DomainException(BillingError.NotFound);
        return new(sheet.Number, sheet.Kind == "ADJUSTMENT" ? "Điều chỉnh bảng thanh toán" : "Bảng thanh toán",
            await store.CustomerNameAsync(sheet.CustomerId, ct), sheet.GrandTotal, sheet.Currency);
    }
}

internal sealed class BillingSigningHandler(BillingService billing, BillingStore store, IUserDirectory users) : ISignableDocumentHandler
{
    public string DocumentType => "PAYMENT_SHEET";
    public async Task<SignableDocument> LoadForSigningAsync(Guid id, CancellationToken ct)
    {
        var sheet = await store.LockAsync(id, ct);
        IReadOnlyList<SignerSpec> signers = [];
        if (sheet.Status == "APPROVED")
        {
            var directors = (await users.FindActiveByRoleAsync("DIRECTOR", ct)).DistinctBy(u => u.Id).OrderBy(u => u.Id).ToArray();
            signers = directors.Select((u, i) => new SignerSpec(u.Id, u.FullName, u.Email ?? "", i + 1)).ToArray();
        }
        return new(DocumentType, id, sheet.Status, true, await store.DepartmentAsync(id, ct) ?? Guid.Empty, signers);
    }
    private async Task Check(Guid id, ICurrentUser actor, string permission, CancellationToken ct)
    {
        if (!actor.IsSystem && !actor.Permissions.Contains(permission)) throw new DomainException(SysErrorCode.SYS_FORBIDDEN);
        _ = await store.FindAsync(id, ct) ?? throw new DomainException(BillingError.NotFound);
    }
    public Task CheckReadAsync(Guid id, ICurrentUser actor, CancellationToken ct) => Check(id, actor, Permission.PAYMENT_SHEET_READ, ct);
    public async Task CheckSendAsync(Guid id, ICurrentUser actor, CancellationToken ct)
    {
        if (!actor.IsSystem && !actor.Roles.Contains("DIRECTOR"))
            throw new DomainException(SysErrorCode.SYS_FORBIDDEN, "Chỉ Ban Giám đốc mới có quyền ký điện tử bảng thanh toán.");
        _ = await store.FindAsync(id, ct) ?? throw new DomainException(BillingError.NotFound);
    }
    public Task OnSigningStartedAsync(Guid id, Guid sessionId, CancellationToken ct) => billing.SigningCallbackAsync(id, sessionId, "SIGNING", null, null, null, ct);
    public Task OnSignedAsync(Guid id, Guid sessionId, Guid fileId, string sha256, CancellationToken ct) => billing.SigningCallbackAsync(id, sessionId, "SIGNED", fileId, sha256, null, ct);
    public Task OnSigningFailedAsync(Guid id, Guid sessionId, string reason, CancellationToken ct) => billing.SigningCallbackAsync(id, sessionId, "APPROVED", null, null, reason, ct);
}

public sealed class BillingDocumentRenderer(BillingStore store) : IDocumentRenderer
{
    public string DocumentType => "PAYMENT_SHEET";
    public async Task<RenderedDocument> RenderAsync(Guid id, CancellationToken ct = default)
    {
        var sheet = await store.FindAsync(id, ct) ?? throw new DomainException(BillingError.NotFound);
        var lines = await store.LinesAsync(id, ct);
        PdfDocuments.EnsureFontResolver();
        var customerName = await store.CustomerNameAsync(sheet.CustomerId, ct);
        var contract = await store.ContractAsync(sheet.ContractId, ct);
        var reconciledName = await store.UserNameAsync(sheet.ReconciledBy, ct)
            ?? await store.UserNameAsync(sheet.CreatedBy, ct);
        var chiefApproval = await store.ChiefAccountantApprovalAsync(id, ct);
        var draft = sheet.Status is not ("APPROVED" or "SIGNING" or "SIGNED" or "ISSUED");
        var document = new MigraDoc.DocumentObjectModel.Document();
        document.Info.Title = sheet.Number;
        var normal = document.Styles["Normal"]!;
        normal.Font.Name = "Arial"; normal.Font.Size = 9.5;
        normal.Font.Color = MigraDoc.DocumentObjectModel.Color.FromRgb(17, 24, 39);
        normal.ParagraphFormat.SpaceAfter = 4;
        var section = document.AddSection();
        section.PageSetup.PageFormat = MigraDoc.DocumentObjectModel.PageFormat.A4;
        section.PageSetup.TopMargin = MigraDoc.DocumentObjectModel.Unit.FromCentimeter(1.6);
        section.PageSetup.BottomMargin = MigraDoc.DocumentObjectModel.Unit.FromCentimeter(1.6);
        section.PageSetup.LeftMargin = MigraDoc.DocumentObjectModel.Unit.FromCentimeter(1.5);
        section.PageSetup.RightMargin = MigraDoc.DocumentObjectModel.Unit.FromCentimeter(1.5);
        var ink = MigraDoc.DocumentObjectModel.Color.FromRgb(17, 24, 39);
        var muted = MigraDoc.DocumentObjectModel.Color.FromRgb(90, 98, 110);
        var lineDark = MigraDoc.DocumentObjectModel.Color.FromRgb(55, 65, 81);
        var lineGrid = MigraDoc.DocumentObjectModel.Color.FromRgb(156, 163, 175);

        // Đầu trang văn thư trắng - đen chuẩn chứng từ kế toán
        var topBar = section.AddTable();
        topBar.Borders.Visible = false;
        topBar.AddColumn(MigraDoc.DocumentObjectModel.Unit.FromCentimeter(11.5));
        topBar.AddColumn(MigraDoc.DocumentObjectModel.Unit.FromCentimeter(6.5));
        var topRow = topBar.AddRow();
        var pOrg = topRow.Cells[0].AddParagraph("CÔNG TY CỔ PHẦN CẢNG PORTFLOW");
        pOrg.Format.Font.Bold = true; pOrg.Format.Font.Size = 9.5; pOrg.Format.Font.Color = ink; pOrg.Format.SpaceAfter = 1;
        var pSubOrg = topRow.Cells[0].AddParagraph("Số 1 Đường Cảng, Phường Tân Thuận, TP. Hồ Chí Minh · MST: 0300000000");
        pSubOrg.Format.Font.Size = 8; pSubOrg.Format.Font.Color = muted; pSubOrg.Format.SpaceAfter = 0;
        var pDocNo = topRow.Cells[1].AddParagraph("Số chứng từ: " + sheet.Number);
        pDocNo.Format.Alignment = MigraDoc.DocumentObjectModel.ParagraphAlignment.Right;
        pDocNo.Format.Font.Bold = true; pDocNo.Format.Font.Size = 9; pDocNo.Format.SpaceAfter = 1;
        var pStatus = topRow.Cells[1].AddParagraph(draft ? "Dự thảo · Chưa phê duyệt" : "Chứng từ đã phê duyệt");
        pStatus.Format.Alignment = MigraDoc.DocumentObjectModel.ParagraphAlignment.Right;
        pStatus.Format.Font.Italic = true; pStatus.Format.Font.Size = 8; pStatus.Format.Font.Color = muted; pStatus.Format.SpaceAfter = 0;
        topRow.Borders.Bottom.Width = 0.75; topRow.Borders.Bottom.Color = lineDark; topRow.BottomPadding = 8;

        var title = section.AddParagraph(sheet.Kind == "ADJUSTMENT" ? "BẢNG ĐIỀU CHỈNH THANH TOÁN" : "BẢNG THANH TOÁN DỊCH VỤ");
        title.Format.Alignment = MigraDoc.DocumentObjectModel.ParagraphAlignment.Center;
        title.Format.Font.Size = 15; title.Format.Font.Bold = true; title.Format.Font.Color = ink;
        title.Format.SpaceBefore = 16; title.Format.SpaceAfter = 12;

        var info = section.AddTable(); info.Borders.Visible = false;
        info.AddColumn(MigraDoc.DocumentObjectModel.Unit.FromCentimeter(4.0));
        info.AddColumn(MigraDoc.DocumentObjectModel.Unit.FromCentimeter(14.0));
        void Info(string label, string value)
        {
            var row = info.AddRow();
            var pL = row.Cells[0].AddParagraph(label + ":");
            pL.Format.Font.Color = muted; pL.Format.SpaceAfter = 0;
            var pV = row.Cells[1].AddParagraph(value);
            pV.Format.Font.Color = ink; pV.Format.SpaceAfter = 0;
            row.TopPadding = 2.5; row.BottomPadding = 2.5;
        }
        Info("Khách hàng", customerName ?? sheet.CustomerId.ToString());
        Info("Hợp đồng", contract?.Number ?? sheet.ContractId.ToString());
        Info("Kỳ thanh toán", $"{sheet.PeriodFrom:dd/MM/yyyy} – {sheet.PeriodTo:dd/MM/yyyy}");
        Info("Đơn vị tiền tệ", sheet.Currency);
        Info("Người lập & đối soát", reconciledName ?? "—");
        if (sheet.AdjustsSheetId is { } parent)
        {
            var source = await store.FindAsync(parent, ct);
            Info("Bảng gốc tham chiếu", source?.Number ?? parent.ToString());
            Info("Hướng điều chỉnh", sheet.AdjustmentEffect == "CREDIT" ? "Giảm công nợ (CREDIT)" : "Tăng công nợ (DEBIT)");
        }

        var heading = section.AddParagraph("CHI TIẾT DỊCH VỤ");
        heading.Format.Font.Bold = true; heading.Format.Font.Size = 10; heading.Format.Font.Color = ink;
        heading.Format.SpaceBefore = 14; heading.Format.SpaceAfter = 6; heading.Format.KeepWithNext = true;

        var table = section.AddTable();
        double[] widths = [1.0, 5.2, 1.8, 2.5, 2.7, 2.1, 2.7];
        foreach (var width in widths) table.AddColumn(MigraDoc.DocumentObjectModel.Unit.FromCentimeter(width));
        table.Format.Font.Size = 8.5;
        table.Borders.Color = lineGrid;
        table.Borders.Width = 0.5;
        table.TopPadding = 6; table.BottomPadding = 6; table.LeftPadding = 5; table.RightPadding = 5;

        var header = table.AddRow();
        header.HeadingFormat = true;
        header.Borders.Top.Width = 0.8; header.Borders.Top.Color = lineDark;
        header.Borders.Bottom.Width = 0.8; header.Borders.Bottom.Color = lineDark;
        string[] headers = ["STT", "Dịch vụ / Khoảng tính phí", "SL tính phí", "Đơn giá", "Thành tiền", "Thuế", "Cộng"];
        for (var i = 0; i < headers.Length; i++)
        {
            var ph = header.Cells[i].AddParagraph(headers[i]);
            ph.Format.Font.Color = ink; ph.Format.Font.Bold = true; ph.Format.SpaceAfter = 0;
            header.Cells[i].VerticalAlignment = MigraDoc.DocumentObjectModel.Tables.VerticalAlignment.Center;
            if (i == 0) ph.Format.Alignment = MigraDoc.DocumentObjectModel.ParagraphAlignment.Center;
            else if (i >= 2) ph.Format.Alignment = MigraDoc.DocumentObjectModel.ParagraphAlignment.Right;
        }

        var vi = CultureInfo.GetCultureInfo("vi-VN");
        string Amount(decimal value) => sheet.Currency == "VND" ? value.ToString("N0", vi) : value.ToString("N2", vi);
        string Qty(decimal value) => value.ToString("0.###", vi);

        foreach (var line in lines)
        {
            var row = table.AddRow();
            row.Cells[0].AddParagraph(line.LineNo.ToString()).Format.Alignment = MigraDoc.DocumentObjectModel.ParagraphAlignment.Center;
            var pName = row.Cells[1].AddParagraph(line.ServiceNameSnapshot);
            pName.Format.Font.Bold = true; pName.Format.SpaceAfter = 1;
            var code = row.Cells[1].AddParagraph($"{line.ServiceCode} · {line.SegmentFrom:dd/MM/yyyy} – {line.SegmentTo:dd/MM/yyyy}");
            code.Format.Font.Size = 7.5; code.Format.Font.Color = muted; code.Format.SpaceAfter = 1;
            var pActual = row.Cells[1].AddParagraph($"Thực tế: {Qty(line.ActualQuantity)} {line.UomSnapshot}");
            pActual.Format.Font.Size = 7.5; pActual.Format.Font.Color = muted; pActual.Format.SpaceAfter = 0;

            var pQty = row.Cells[2].AddParagraph(Qty(line.BilledQuantity));
            pQty.Format.SpaceAfter = 1;
            var pUom = row.Cells[2].AddParagraph(line.UomSnapshot);
            pUom.Format.Font.Size = 7.5; pUom.Format.Font.Color = muted; pUom.Format.SpaceAfter = 0;

            row.Cells[3].AddParagraph(Amount(line.UnitPriceSnapshot)).Format.SpaceAfter = 0;
            row.Cells[4].AddParagraph(Amount(line.Amount)).Format.SpaceAfter = 0;

            var pTax = row.Cells[5].AddParagraph(Amount(line.TaxAmount));
            pTax.Format.SpaceAfter = 1;
            var pRate = row.Cells[5].AddParagraph(line.TaxRateSnapshot.ToString("P0", vi));
            pRate.Format.Font.Size = 7.5; pRate.Format.Font.Color = muted; pRate.Format.SpaceAfter = 0;

            var pSum = row.Cells[6].AddParagraph(Amount(line.Amount + line.TaxAmount));
            pSum.Format.Font.Bold = true; pSum.Format.SpaceAfter = 0;

            for (var i = 2; i < 7; i++) row.Cells[i].Format.Alignment = MigraDoc.DocumentObjectModel.ParagraphAlignment.Right;
        }

        var gap = section.AddParagraph(); gap.Format.SpaceAfter = 4;
        var totals = section.AddTable();
        totals.Borders.Visible = false;
        totals.AddColumn(MigraDoc.DocumentObjectModel.Unit.FromCentimeter(11.0));
        totals.AddColumn(MigraDoc.DocumentObjectModel.Unit.FromCentimeter(7.0));
        void Total(string label, decimal value, bool emphasis = false)
        {
            var row = totals.AddRow(); row.TopPadding = emphasis ? 7 : 4; row.BottomPadding = emphasis ? 7 : 4;
            var pl = row.Cells[0].AddParagraph(label); pl.Format.SpaceAfter = 0;
            var pv = row.Cells[1].AddParagraph(Amount(value) + " " + sheet.Currency); pv.Format.SpaceAfter = 0;
            row.Cells[1].Format.Alignment = MigraDoc.DocumentObjectModel.ParagraphAlignment.Right;
            if (emphasis)
            {
                row.Borders.Top.Width = 0.8; row.Borders.Top.Color = lineDark;
                row.Borders.Bottom.Width = 1.2; row.Borders.Bottom.Color = lineDark;
                row.Format.Font.Color = ink; row.Format.Font.Bold = true; row.Format.Font.Size = 11;
            }
        }
        Total("Thành tiền trước thuế", sheet.Subtotal);
        Total("Thuế GTGT", sheet.TaxTotal);
        Total("TỔNG THANH TOÁN", sheet.GrandTotal, true);

        // Khung chữ ký 3 cột chuẩn chứng từ kế toán: Trái = Khách hàng | Giữa = Kế toán trưởng (ký OTP tích xanh) | Phải = Ban Giám đốc (ký + mộc tròn đỏ)
        var sigGap = section.AddParagraph(); sigGap.Format.SpaceBefore = 18;
        var sigTable = section.AddTable();
        sigTable.Borders.Visible = false;
        for (var i = 0; i < 3; i++) sigTable.AddColumn(MigraDoc.DocumentObjectModel.Unit.FromCentimeter(6.0));
        var sigRow = sigTable.AddRow();
        var cols = new (string Heading, string Hint, string? Name, string Role)[]
        {
            ("ĐẠI DIỆN KHÁCH HÀNG", "(Ký, xác nhận đối chiếu)", customerName ?? "Đại diện Khách hàng", "Bên sử dụng dịch vụ"),
            ("PHÒNG KẾ TOÁN", "(Kế toán trưởng kiểm duyệt)", chiefApproval?.ApproverName, "Kế toán trưởng"),
            ("BAN GIÁM ĐỐC", "(Ký duyệt & đóng dấu)", null, "Tổng Giám đốc"),
        };
        for (var i = 0; i < 3; i++)
        {
            var pHead = sigRow.Cells[i].AddParagraph(cols[i].Heading);
            pHead.Format.Alignment = MigraDoc.DocumentObjectModel.ParagraphAlignment.Center;
            pHead.Format.Font.Bold = true; pHead.Format.Font.Size = 9; pHead.Format.Font.Color = ink;
            var pHint = sigRow.Cells[i].AddParagraph(cols[i].Hint);
            pHint.Format.Alignment = MigraDoc.DocumentObjectModel.ParagraphAlignment.Center;
            pHint.Format.Font.Italic = true; pHint.Format.Font.Size = 8; pHint.Format.Font.Color = muted;
            var footerText = string.IsNullOrWhiteSpace(cols[i].Name)
                ? cols[i].Role
                : cols[i].Name + "\n" + cols[i].Role;
            var pName = sigRow.Cells[i].AddParagraph(footerText);
            pName.Format.SpaceBefore = 132;
            pName.Format.Alignment = MigraDoc.DocumentObjectModel.ParagraphAlignment.Center;
            pName.Format.Font.Size = 8.5;
        }

        var note = section.AddParagraph(draft
            ? "Bản dự thảo phục vụ đối chiếu và trình duyệt; không thay thế chứng từ đã ký hoặc phát hành."
            : "Số liệu được chụp tại thời điểm tính phí. Bản đã ký điện tử có đóng dấu mộc công ty được lưu trữ toàn vẹn theo phiên ký.");
        note.Format.SpaceBefore = 14; note.Format.Font.Size = 8; note.Format.Font.Color = muted;
        var footer = section.Footers.Primary.AddParagraph("PORTFLOW  •  " + sheet.Number + "                                      Trang ");
        footer.AddPageField(); footer.AddText(" / "); footer.AddNumPagesField();
        footer.Format.Font.Size = 7.5; footer.Format.Font.Color = muted;
        var renderer = new MigraDoc.Rendering.PdfDocumentRenderer { Document = document };
        renderer.RenderDocument();
        var pdf = renderer.PdfDocument;
        if (pdf.PageCount > 0)
        {
            var lastPage = pdf.Pages[pdf.PageCount - 1];
            var lastInfos = renderer.DocumentRenderer?.FormattedDocument?.GetRenderInfos(pdf.PageCount);
            var sigInfo = lastInfos?.LastOrDefault(ri => ri.DocumentObject == sigTable);
            var sigTop = sigInfo?.LayoutInfo.ContentArea.Y.Point ?? (lastPage.Height.Point - 220.0);

            // Ghi tọa độ đóng mộc đỏ cột BAN GIÁM ĐỐC (cột 3: leftMargin 42.5 + 2.5 * 170.08 = 467.7, center - 76 = 391.7)
            var directorX = 391.7;
            var directorY = Math.Min(sigTop + 32.0, lastPage.Height.Point - 188.0);
            pdf.Info.Keywords = $"SIG_POS:{directorX.ToString("F1", CultureInfo.InvariantCulture)},{directorY.ToString("F1", CultureInfo.InvariantCulture)}";

            // Nếu Kế toán trưởng đã ký duyệt OTP ở bước 1 → vẽ khung chữ ký cá nhân tích xanh (KHÔNG mộc đỏ) ở cột PHÒNG KẾ TOÁN (cột 2: center = 297.6)
            if (chiefApproval is { } approved)
            {
                using var gfx = XGraphics.FromPdfPage(lastPage, XGraphicsPdfPageOptions.Append);
                var chiefX = 297.6 - 76.0;
                var chiefY = Math.Min(sigTop + 36.0, lastPage.Height.Point - 170.0);
                var approvedTimeText = approved.ApprovedAt.ToOffset(TimeSpan.FromHours(7)).ToString("dd/MM/yyyy HH:mm:ss");
                PdfDocuments.DrawPersonalSignatureBox(
                    gfx,
                    chiefX,
                    chiefY,
                    approved.ApproverName,
                    approvedTimeText,
                    "Phòng Kế toán",
                    "ĐÃ KÝ DUYỆT KẾ TOÁN");
            }
        }
        using var output = new MemoryStream(); pdf.Save(output, false);
        return new(sheet.Number + ".pdf", RenderedDocument.PDF, output.ToArray(), draft);
    }
}

internal sealed class BillingNotifications<TEvent>(BillingStore billing, NotificationStore notifications, ITransactionRunner tx,
    IBusinessClock clock, DomainEventPublisher events) : IDomainEventListener<TEvent> where TEvent : IDomainEvent
{
    public Task HandleAsync(TEvent e, CancellationToken ct) => e switch
    {
        SigningCompleted done when done.DocumentType == "PAYMENT_SHEET" => Deliver(done, done.DocumentId, "Bảng thanh toán đã ký", "Ký điện tử hoàn tất.", ct),
        SigningFailed failed when failed.DocumentType == "PAYMENT_SHEET" => Deliver(failed, failed.DocumentId, "Ký bảng thanh toán chưa thành công", failed.Reason, ct),
        BillingIssued issued => Deliver(issued, issued.SheetId, "Bảng thanh toán đã phát hành", issued.Number, ct),
        _ => Task.CompletedTask
    };
    private Task Deliver(IDomainEvent e, Guid id, string title, string body, CancellationToken ct) => tx.ExecuteAsync(async token =>
    {
        var sheet = await billing.FindAsync(id, token) ?? throw new DomainException(BillingError.NotFound);
        var item = PortFlow.Notification.Domain.Notification.Create(sheet.CreatedBy, e.Metadata, e.GetType().Name,
            title, body, $"/billing/{id}", clock.Now());
        if (await notifications.InsertAsync(item, token))
            await events.PublishAsync(new NotificationCreated(e.Metadata with { EventId = PortFlow.Shared.Id.UuidV7.Next() }, item.Id, sheet.CreatedBy), token);
    }, ct);
}

internal sealed class BillingConstraintMapping : IConstraintErrorMapping
{
    public IReadOnlyDictionary<string, IErrorCode> Mappings { get; } = new Dictionary<string, IErrorCode>
    {
        ["uq_billing_original_period"] = BillingError.InvalidInput,
        ["uq_billing_line_no"] = BillingError.InvalidInput,
        ["payment_sheet_number_key"] = BillingError.InvalidInput,
        ["ck_billing_amount"] = BillingError.NegativeTotal,
        ["ck_billing_line_amount"] = BillingError.InvalidInput
    };
}
