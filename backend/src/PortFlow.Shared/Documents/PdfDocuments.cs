using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace PortFlow.Shared.Documents;

public static class PdfDocuments
{
    private static readonly object Sync = new();
    private static readonly XPdfFontOptions Unicode = new(PdfFontEncoding.Unicode);
    public static void EnsureFontResolver() { lock (Sync) { GlobalFontSettings.FontResolver ??= new DocumentFontResolver(); } }
    private static void Init() => EnsureFontResolver();

    public static byte[] Render(string title, IEnumerable<string> lines)
    {
        Init();
        using var document = new PdfDocument();
        document.Info.Title = title;
        AddTextPages(document, new[] { title, "" }.Concat(lines));
        using var output = new MemoryStream();
        document.Save(output, false);
        return output.ToArray();
    }

    /// <summary>
    /// Đóng dấu mộc tròn đỏ công ty + khung chữ ký điện tử trực tiếp vào cột chữ ký Ban Giám đốc (tay phải)
    /// trên trang cuối của tài liệu gốc.
    /// </summary>
    public static byte[] AppendSimulationPage(byte[] original, IEnumerable<string> lines)
    {
        Init();
        var lineList = lines.ToList();
        using var input = new MemoryStream(original);
        using var document = PdfReader.Open(input, PdfDocumentOpenMode.Modify);

        var signerName = ExtractSignerName(lineList) ?? "Ban Giám đốc PortFlow";
        var signedTime = ExtractTimestamp(lineList) ?? DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(7)).ToString("dd/MM/yyyy HH:mm:ss");

        // Đóng trực tiếp khung chữ ký điện tử + dấu mộc tròn đỏ công ty đúng vào vị trí cột BAN GIÁM ĐỐC của trang cuối
        if (document.PageCount > 0)
        {
            var lastPage = document.Pages[document.PageCount - 1];
            using var gfx = XGraphics.FromPdfPage(lastPage, XGraphicsPdfPageOptions.Append);
            var w = lastPage.Width.Point;
            var h = lastPage.Height.Point;
            var (sealX, sealY) = TryParseSignaturePosition(document.Info.Keywords, w - 210, h - 185);
            DrawDigitalSealAndSignature(gfx, sealX, sealY, signerName, signedTime);
        }

        using var output = new MemoryStream();
        document.Save(output, false);
        return output.ToArray();
    }

    /// <summary>
    /// Vẽ khung chữ ký điện tử hợp lệ kèm dấu mộc tròn đỏ công ty (to hơn, đặt phía dưới đè nhẹ lên cạnh dưới khung ký).
    /// </summary>
    public static void DrawDigitalSealAndSignature(XGraphics gfx, double x, double y, string signerName, string signedAtText, string companyName = "CÔNG TY CP CẢNG PORTFLOW")
    {
        var stampRed = XColor.FromArgb(204, 24, 30);
        var stampFill = XColor.FromArgb(18, 204, 24, 30);
        var validGreen = XColor.FromArgb(22, 128, 60);
        var boxFill = XColor.FromArgb(245, 255, 249, 249);

        var penOuter = new XPen(stampRed, 2.2);
        var penInner = new XPen(stampRed, 0.95);
        var penBox = new XPen(stampRed, 1.1);
        var brushRed = new XSolidBrush(stampRed);
        var brushGreen = new XSolidBrush(validGreen);
        var brushBox = new XSolidBrush(boxFill);
        var brushSealBg = new XSolidBrush(stampFill);

        // 1. Khung chữ ký số nằm căn giữa cột Ban Giám đốc
        const double boxWidth = 152.0;
        const double boxHeight = 54.0;
        var boxRect = new XRect(x, y, boxWidth, boxHeight);
        gfx.DrawRectangle(penBox, brushBox, boxRect);

        var fTitle = new XFont("Arial", 6.8, XFontStyleEx.Bold, Unicode);
        var fSmall = new XFont("Arial", 6.2, XFontStyleEx.Regular, Unicode);
        var fTiny = new XFont("Arial", 5.5, XFontStyleEx.Regular, Unicode);
        var fSealBold = new XFont("Arial", 7.2, XFontStyleEx.Bold, Unicode);
        var fSealSub = new XFont("Arial", 5.8, XFontStyleEx.Bold, Unicode);
        var fSealMst = new XFont("Arial", 5.2, XFontStyleEx.Regular, Unicode);

        // Dấu tích xanh vector sắc nét
        var penCheck = new XPen(validGreen, 1.45) { LineCap = XLineCap.Round, LineJoin = XLineJoin.Round };
        gfx.DrawLines(penCheck,
        [
            new XPoint(boxRect.X + 7, boxRect.Y + 9.8),
            new XPoint(boxRect.X + 9.8, boxRect.Y + 12.8),
            new XPoint(boxRect.X + 15.0, boxRect.Y + 6.6),
        ]);
        gfx.DrawString("ĐÃ KÝ ĐIỆN TỬ (VALID)", fTitle, brushGreen, new XPoint(boxRect.X + 18, boxRect.Y + 12.2));
        gfx.DrawString("Ký bởi: " + Truncate(signerName, 24), fSmall, brushRed, new XPoint(boxRect.X + 7, boxRect.Y + 23.5));
        gfx.DrawString("Đơn vị: " + Truncate(companyName, 25), fTiny, brushRed, new XPoint(boxRect.X + 7, boxRect.Y + 32.8));
        gfx.DrawString("Thời gian: " + Truncate(signedAtText, 22), fTiny, brushRed, new XPoint(boxRect.X + 7, boxRect.Y + 41.5));
        gfx.DrawString("Chứng thực bởi PortFlow E-Sign", fTiny, XBrushes.DimGray, new XPoint(boxRect.X + 7, boxRect.Y + 49.5));

        // 2. Dấu mộc tròn đỏ công ty to hơn, đặt phía dưới khung ký và chỉ đè nhẹ lên mép dưới khung (không che dòng Thời gian hay chữ chức danh bên dưới)
        var cx = boxRect.X + boxWidth / 2.0;
        var cy = boxRect.Y + boxHeight + 28.0; // đỉnh vòng tròn = boxBottom - 10pt (chỉ chạm nhẹ mép dưới khung)
        var rOuter = 38.0;
        var rMid = 34.8;
        var rInner = 21.5;

        gfx.DrawEllipse(penOuter, brushSealBg, cx - rOuter, cy - rOuter, rOuter * 2, rOuter * 2);
        gfx.DrawEllipse(penInner, cx - rMid, cy - rMid, rMid * 2, rMid * 2);
        gfx.DrawEllipse(penInner, cx - rInner, cy - rInner, rInner * 2, rInner * 2);

        // Hai ngôi sao 5 cánh cân đối giữa vành ngoài và vòng trong
        DrawFivePointStar(gfx, brushRed, cx - 28.2, cy, 3.0, 1.2);
        DrawFivePointStar(gfx, brushRed, cx + 28.2, cy, 3.0, 1.2);

        var centerFmt = new XStringFormat { Alignment = XStringAlignment.Center, LineAlignment = XLineAlignment.Center };
        gfx.DrawString("CÔNG TY CP", fSealSub, brushRed, new XRect(cx - 30, cy - 31.5, 60, 10), centerFmt);
        gfx.DrawString("PORTFLOW", fSealBold, brushRed, new XRect(cx - 21, cy - 9.5, 42, 10), centerFmt);
        gfx.DrawString("ĐÃ KÝ SỐ", fSealSub, brushRed, new XRect(cx - 21, cy + 2.5, 42, 9), centerFmt);
        gfx.DrawString("MST 0300000000", fSealMst, brushRed, new XRect(cx - 28, cy + 21.5, 56, 9), centerFmt);
    }

    private static (double X, double Y) TryParseSignaturePosition(string? keywords, double fallbackX, double fallbackY)
    {
        if (!string.IsNullOrWhiteSpace(keywords))
        {
            const string marker = "SIG_POS:";
            var idx = keywords.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                var part = keywords[(idx + marker.Length)..].Split(' ', ';', '|')[0];
                var coords = part.Split(',');
                if (coords.Length == 2 &&
                    double.TryParse(coords[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var px) &&
                    double.TryParse(coords[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var py))
                {
                    return (px, py);
                }
            }
        }
        return (fallbackX, fallbackY);
    }

    /// <summary>
    /// Vẽ khung chữ ký điện tử cá nhân (KHÔNG có dấu mộc tròn đỏ công ty — dành cho Trưởng phòng Khai thác / Kế toán trưởng ký OTP chịu trách nhiệm).
    /// </summary>
    public static void DrawPersonalSignatureBox(
        XGraphics gfx,
        double x,
        double y,
        string signerName,
        string signedAtText,
        string departmentLabel = "Phòng Khai thác",
        string headingText = "ĐÃ KÝ XÁC NHẬN SỐ LIỆU")
    {
        var validGreen = XColor.FromArgb(22, 130, 54);
        var navyInk = XColor.FromArgb(17, 62, 95);
        var boxFill = XColor.FromArgb(245, 252, 246);
        var penBox = new XPen(validGreen, 1.0);
        var brushGreen = new XSolidBrush(validGreen);
        var brushNavy = new XSolidBrush(navyInk);
        var brushBox = new XSolidBrush(boxFill);

        var boxRect = new XRect(x, y, 152, 60);
        gfx.DrawRectangle(penBox, brushBox, boxRect);

        var fTitle = new XFont("Arial", 6.6, XFontStyleEx.Bold, Unicode);
        var fSmall = new XFont("Arial", 6.2, XFontStyleEx.Regular, Unicode);
        var fTiny = new XFont("Arial", 5.6, XFontStyleEx.Regular, Unicode);

        var penCheck = new XPen(validGreen, 1.4) { LineCap = XLineCap.Round, LineJoin = XLineJoin.Round };
        gfx.DrawLines(penCheck,
        [
            new XPoint(boxRect.X + 7, boxRect.Y + 10.5),
            new XPoint(boxRect.X + 9.8, boxRect.Y + 13.5),
            new XPoint(boxRect.X + 15.2, boxRect.Y + 7.2),
        ]);
        gfx.DrawString(headingText, fTitle, brushGreen, new XPoint(boxRect.X + 18, boxRect.Y + 13));
        gfx.DrawString("Ký bởi: " + Truncate(signerName, 25), fSmall, brushNavy, new XPoint(boxRect.X + 6, boxRect.Y + 25));
        gfx.DrawString("Bộ phận: " + Truncate(departmentLabel, 24), fTiny, brushNavy, new XPoint(boxRect.X + 6, boxRect.Y + 35));
        gfx.DrawString("Thời gian: " + Truncate(signedAtText, 24), fTiny, brushNavy, new XPoint(boxRect.X + 6, boxRect.Y + 45));
        gfx.DrawString("Xác thực OTP · PortFlow", fTiny, XBrushes.DimGray, new XPoint(boxRect.X + 6, boxRect.Y + 54));
    }

    private static void DrawFivePointStar(XGraphics gfx, XBrush brush, double cx, double cy, double rOuter, double rInner)
    {
        var pts = new XPoint[10];
        for (var i = 0; i < 10; i++)
        {
            var angle = -Math.PI / 2.0 + i * Math.PI / 5.0;
            var r = (i % 2 == 0) ? rOuter : rInner;
            pts[i] = new XPoint(cx + r * Math.Cos(angle), cy + r * Math.Sin(angle));
        }
        gfx.DrawPolygon(brush, pts, XFillMode.Winding);
    }

    /// <summary>
    /// Xuất Biên bản Đối soát &amp; Xác nhận Sản lượng (PDF) có bảng đối chiếu chênh lệch,
    /// khung chữ ký 3 cột chuẩn văn thư (Khách hàng | Phòng Khai thác | Ban Giám đốc)
    /// và tự động đóng dấu mộc đỏ + chữ ký điện tử khi đã ký xác nhận.
    /// </summary>
    public static byte[] RenderVolumeStatement(
        string contractNumber,
        string customerName,
        string periodRange,
        string statusText,
        string? departmentSignerName,
        string? signedAtText,
        string? signatureHash,
        bool isSigned,
        IReadOnlyList<(string Date, string ServiceCode, string PortQty, string CustomerQty, string Diff, string Uom, string ConfirmedBy, bool HasDiff)> rows)
    {
        Init();
        using var doc = new PdfDocument();
        doc.Info.Title = $"BienBanSanLuong_{contractNumber}_{periodRange}";

        var page = doc.AddPage();
        page.Size = PdfSharp.PageSize.A4;
        var gfx = XGraphics.FromPdfPage(page);

        var inkBlack = XColor.FromArgb(17, 24, 39);
        var mutedGray = XColor.FromArgb(85, 92, 102);
        var diffRed = XColor.FromArgb(185, 28, 28);
        var headerPen = new XPen(XColor.FromArgb(55, 65, 81), 0.75);
        var borderPen = new XPen(XColor.FromArgb(156, 163, 175), 0.5);

        var brushInk = new XSolidBrush(inkBlack);
        var brushMuted = new XSolidBrush(mutedGray);
        var fBold11 = new XFont("Arial", 10.5, XFontStyleEx.Bold, Unicode);
        var fMotto = new XFont("Arial", 9.5, XFontStyleEx.Bold, Unicode);
        var fTitle = new XFont("Arial", 13.5, XFontStyleEx.Bold, Unicode);
        var fMeta = new XFont("Arial", 9, XFontStyleEx.Regular, Unicode);
        var fMetaBold = new XFont("Arial", 9, XFontStyleEx.Bold, Unicode);
        var fTblHead = new XFont("Arial", 8.2, XFontStyleEx.Bold, Unicode);
        var fTbl = new XFont("Arial", 8.2, XFontStyleEx.Regular, Unicode);
        var fSmall = new XFont("Arial", 7.6, XFontStyleEx.Regular, Unicode);
        var fSmallItalic = new XFont("Arial", 7.8, XFontStyleEx.Italic, Unicode);
        var center = new XStringFormat { Alignment = XStringAlignment.Center, LineAlignment = XLineAlignment.Center };

        try
        {
            double y = 38;
            gfx.DrawString("CỘNG HÒA XÃ HỘI CHỦ NGHĨA VIỆT NAM", fBold11, brushInk, new XRect(40, y, 515, 15), center);
            y += 16;
            gfx.DrawString("Độc lập – Tự do – Hạnh phúc", fMotto, brushInk, new XRect(40, y, 515, 14), center);
            y += 16;
            gfx.DrawLine(headerPen, 232, y, 363, y);
            y += 18;
            gfx.DrawString("BIÊN BẢN ĐỐI SOÁT & XÁC NHẬN SẢN LƯỢNG", fTitle, brushInk, new XRect(40, y, 515, 20), center);
            y += 30;

            gfx.DrawString($"Hợp đồng: {contractNumber}", fMetaBold, brushInk, new XPoint(40, y));
            gfx.DrawString($"Kỳ sản lượng: {periodRange}", fMeta, brushInk, new XPoint(315, y));
            y += 16;
            gfx.DrawString($"Khách hàng: {Truncate(customerName, 44)}", fMeta, brushInk, new XPoint(40, y));
            gfx.DrawString($"Trạng thái: {statusText}", fMeta, brushInk, new XPoint(315, y));
            y += 16;
            if (!string.IsNullOrWhiteSpace(departmentSignerName))
            {
                gfx.DrawString($"Người ký xác nhận chịu trách nhiệm: {departmentSignerName} ({signedAtText ?? "—"})", fMeta, brushInk, new XPoint(40, y));
                y += 16;
            }
            if (!string.IsNullOrWhiteSpace(signatureHash))
            {
                gfx.DrawString($"Mã xác thực toàn vẹn (SHA-256): {signatureHash}", fSmall, brushMuted, new XPoint(40, y));
                y += 14;
            }

            y += 12;
            double[] colX = [40, 100, 196, 250, 304, 362, 434, 555];
            string[] headers = ["Ngày", "Mã dịch vụ", "Cảng ghi", "KH báo", "Chênh lệch", "ĐVT", "Người xác nhận"];

            void DrawHeader()
            {
                gfx.DrawRectangle(headerPen, XBrushes.White, colX[0], y, colX[^1] - colX[0], 22);
                for (var i = 1; i < colX.Length - 1; i++)
                    gfx.DrawLine(borderPen, colX[i], y, colX[i], y + 22);
                for (var i = 0; i < headers.Length; i++)
                    gfx.DrawString(headers[i], fTblHead, brushInk, new XRect(colX[i] + 4, y, colX[i + 1] - colX[i] - 8, 22), XStringFormats.CenterLeft);
                y += 22;
            }

            DrawHeader();
            for (var idx = 0; idx < rows.Count; idx++)
            {
                if (y > 650)
                {
                    gfx.Dispose();
                    page = doc.AddPage();
                    page.Size = PdfSharp.PageSize.A4;
                    gfx = XGraphics.FromPdfPage(page);
                    y = 44;
                    DrawHeader();
                }

                var r = rows[idx];
                gfx.DrawRectangle(borderPen, XBrushes.White, colX[0], y, colX[^1] - colX[0], 20);
                for (var i = 1; i < colX.Length - 1; i++)
                    gfx.DrawLine(borderPen, colX[i], y, colX[i], y + 20);

                var diffBrush = r.HasDiff ? new XSolidBrush(diffRed) : brushInk;
                string[] vals = [r.Date, Truncate(r.ServiceCode, 16), r.PortQty, r.CustomerQty, r.Diff, Truncate(r.Uom, 12), Truncate(r.ConfirmedBy, 20)];
                for (var i = 0; i < vals.Length; i++)
                {
                    var cellFont = i == 4 && r.HasDiff ? fTblHead : fTbl;
                    gfx.DrawString(vals[i], cellFont, i == 4 && r.HasDiff ? diffBrush : brushInk, new XRect(colX[i] + 4, y, colX[i + 1] - colX[i] - 8, 20), XStringFormats.CenterLeft);
                }
                y += 20;
            }

            if (y > 590)
            {
                gfx.Dispose();
                page = doc.AddPage();
                page.Size = PdfSharp.PageSize.A4;
                gfx = XGraphics.FromPdfPage(page);
                y = 50;
            }

            // Khung chữ ký 2 cột gọn thoáng: Trái = Đại diện Khách hàng | Phải = Phòng Khai thác (ký OTP tích xanh, không mộc đỏ)
            y += 28;
            var leftX = 40.0;
            var rightX = 305.0;
            const double colWidth = 250.0;

            gfx.DrawString("ĐẠI DIỆN KHÁCH HÀNG", fTblHead, brushInk, new XRect(leftX, y, colWidth, 14), center);
            gfx.DrawString("(Ký, xác nhận đối soát)", fSmallItalic, brushMuted, new XRect(leftX, y + 15, colWidth, 12), center);
            DrawCenteredWrapped(gfx, customerName, fTbl, brushInk, leftX + 10, y + 104, colWidth - 20, 12, center);

            gfx.DrawString("PHÒNG KHAI THÁC", fTblHead, brushInk, new XRect(rightX, y, colWidth, 14), center);
            gfx.DrawString("(Ký, chịu trách nhiệm số liệu)", fSmallItalic, brushMuted, new XRect(rightX, y + 15, colWidth, 12), center);
            gfx.DrawString(departmentSignerName ?? "Trưởng phòng Khai thác", fTbl, brushInk, new XRect(rightX, y + 104, colWidth, 14), center);

            if (isSigned)
            {
                // Phòng Khai thác chỉ ký khung chữ ký điện tử cá nhân tại cột phải (KHÔNG đóng dấu mộc tròn đỏ công ty)
                DrawPersonalSignatureBox(
                    gfx,
                    rightX + (colWidth - 152.0) / 2.0,
                    y + 34,
                    departmentSignerName ?? "Trưởng phòng Khai thác",
                    signedAtText ?? DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(7)).ToString("dd/MM/yyyy HH:mm:ss"),
                    "Phòng Khai thác",
                    "ĐÃ KÝ XÁC NHẬN SỐ LIỆU");
            }
        }
        finally
        {
            gfx.Dispose();
        }

        using var output = new MemoryStream();
        doc.Save(output, false);
        return output.ToArray();
    }

    private static void DrawCenteredWrapped(XGraphics gfx, string text, XFont font, XBrush brush, double x, double y, double maxWidth, double lineHeight, XStringFormat center)
    {
        var words = (text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var lines = new List<string>();
        var current = "";
        foreach (var word in words)
        {
            var candidate = current.Length == 0 ? word : current + " " + word;
            if (current.Length > 0 && gfx.MeasureString(candidate, font).Width > maxWidth)
            {
                lines.Add(current);
                current = word;
            }
            else
            {
                current = candidate;
            }
        }
        if (current.Length > 0) lines.Add(current);
        for (var i = 0; i < Math.Min(lines.Count, 3); i++)
            gfx.DrawString(lines[i], font, brush, new XRect(x, y + i * lineHeight, maxWidth, lineHeight + 2), center);
    }

    private static string? ExtractSignerName(IReadOnlyList<string> lines)
    {
        foreach (var l in lines)
        {
            if (l.Contains("Người ký", StringComparison.OrdinalIgnoreCase))
            {
                var idx = l.IndexOf(':');
                if (idx >= 0 && idx + 1 < l.Length)
                {
                    var val = l[(idx + 1)..].Trim();
                    var paren = val.IndexOf('(');
                    return (paren > 0 ? val[..paren] : val).Trim();
                }
            }
        }
        return null;
    }

    private static string? ExtractTimestamp(IReadOnlyList<string> lines)
    {
        foreach (var l in lines)
        {
            if (l.StartsWith("Thời điểm:", StringComparison.OrdinalIgnoreCase))
            {
                var raw = l["Thời điểm:".Length..].Trim();
                if (DateTimeOffset.TryParse(raw, out var dto))
                    return dto.ToOffset(TimeSpan.FromHours(7)).ToString("dd/MM/yyyy HH:mm:ss");
                return raw;
            }
        }
        return null;
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    private static void AddTextPages(PdfDocument doc, IEnumerable<string> lines)
    {
        XGraphics? graphics = null;
        double y = 0;
        var font = new XFont("Arial", 11, XFontStyleEx.Regular, Unicode);
        try
        {
            foreach (var paragraph in lines)
            {
                var words = (paragraph ?? "").Replace("\r", "").Replace("\n", " \n ").Split(' ');
                var line = "";
                foreach (var word in words)
                {
                    if (word == "\n" || (line.Length > 0 && Width(line + " " + word) > 480))
                    {
                        Draw(line);
                        line = word == "\n" ? "" : word;
                    }
                    else line += (line.Length == 0 ? "" : " ") + word;
                }
                Draw(line);
            }
            double Width(string value) { if (graphics is null) NewPage(); return graphics!.MeasureString(value, font).Width; }
            void NewPage() { graphics?.Dispose(); var page = doc.AddPage(); page.Size = PdfSharp.PageSize.A4; graphics = XGraphics.FromPdfPage(page); y = 50; }
            void Draw(string text) { if (graphics is null || y > 780) NewPage(); graphics!.DrawString(text, font, XBrushes.Black, new XPoint(48, y)); y += 18; }
        }
        finally { graphics?.Dispose(); }
    }

    private sealed class DocumentFontResolver : IFontResolver
    {
        private static readonly byte[] RegularFont = LoadEmbedded("LiberationSans-Regular.ttf", "arial.ttf");
        private static readonly byte[] BoldFont = LoadEmbedded("LiberationSans-Bold.ttf", "arialbd.ttf");
        private static readonly byte[] ItalicFont = LoadEmbedded("LiberationSans-Italic.ttf", "ariali.ttf");
        private static readonly byte[] BoldItalicFont = LoadEmbedded("LiberationSans-BoldItalic.ttf", "arialbi.ttf");

        public FontResolverInfo ResolveTypeface(string familyName, bool bold, bool italic) =>
            (bold, italic) switch
            {
                (true, true) => new("PortFlow-BoldItalic"),
                (true, false) => new("PortFlow-Bold"),
                (false, true) => new("PortFlow-Italic"),
                _ => new("PortFlow-Regular"),
            };

        public byte[] GetFont(string faceName) => faceName switch
        {
            "PortFlow-BoldItalic" => BoldItalicFont,
            "PortFlow-Bold" => BoldFont,
            "PortFlow-Italic" => ItalicFont,
            _ => RegularFont,
        };

        private static byte[] LoadEmbedded(string suffix, string windowsFileName)
        {
            var assembly = typeof(PdfDocuments).Assembly;
            var name = assembly.GetManifestResourceNames().SingleOrDefault(n => n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
            if (name is not null)
            {
                using var stream = assembly.GetManifestResourceStream(name)!;
                using var ms = new MemoryStream();
                stream.CopyTo(ms);
                return ms.ToArray();
            }
            var fallback = new[] { Environment.GetEnvironmentVariable("PORTFLOW_PDF_FONT"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), windowsFileName),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "arial.ttf") }
                .FirstOrDefault(p => p is not null && File.Exists(p));
            return fallback is not null ? File.ReadAllBytes(fallback) : throw new InvalidOperationException("Missing embedded Unicode font: " + suffix);
        }
    }
}
