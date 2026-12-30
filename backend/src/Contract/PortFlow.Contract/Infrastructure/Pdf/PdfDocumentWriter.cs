using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;
using NodaTime;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PortFlow.Shared.Config;
using PortFlow.Shared.Documents;

namespace PortFlow.Contract.Infrastructure.Pdf;
public sealed record PdfDocumentModel(string Title, string Number, IReadOnlyList<string> HeaderLines, IReadOnlyList<Party> Parties, IReadOnlyList<Section> Sections, IReadOnlyList<Signature> Signatures, string Footer, bool Draft, Instant IssuedAt);
public sealed record Party(string Heading, IReadOnlyList<Row> Rows);
public sealed record Row(string Label, string? Value);
public sealed record Section(string Heading, IReadOnlyList<string> Paragraphs, Table? Table = null);
public sealed record Table(IReadOnlyList<string> Headers, IReadOnlyList<IReadOnlyList<string>> Rows, IReadOnlyList<int> Widths);
public sealed record Signature(string Heading, string? Name, string? Position);
/// <summary>Cross-platform replacement for OpenPDF: embedded DejaVu fonts, A4, tables, footer, draft watermark.</summary>
// F04-local rendering dependency; not an interface exposed to other modules.
public interface IPdfDocumentWriter
{
    byte[] Write(PdfDocumentModel model);
}

public sealed class PdfDocumentWriter : IPdfDocumentWriter
{
    public const string Watermark = "DỰ THẢO – CHƯA CÓ HIỆU LỰC";
    public PdfDocumentWriter()
    {
        PdfDocuments.EnsureFontResolver();
    }

    public byte[] Write(PdfDocumentModel model)
    {
        var doc = new Document();
        doc.Info.Title = model.Title + " " + model.Number;
        var normal = doc.Styles[StyleNames.Normal]!;
        normal.Font.Name = "Arial";
        normal.Font.Size = 10;
        normal.Font.Color = Color.FromRgb(17, 24, 39);
        normal.ParagraphFormat.SpaceAfter = 3;
        normal.ParagraphFormat.LineSpacingRule = LineSpacingRule.Multiple;
        normal.ParagraphFormat.LineSpacing = 1.15;
        var section = doc.AddSection();
        section.PageSetup.PageFormat = PageFormat.A4;
        section.PageSetup.LeftMargin = 56;
        section.PageSetup.RightMargin = 56;
        section.PageSetup.TopMargin = 50;
        section.PageSetup.BottomMargin = 60;
        var nation = section.AddParagraph("CỘNG HÒA XÃ HỘI CHỦ NGHĨA VIỆT NAM");
        nation.Format.Alignment = ParagraphAlignment.Center;
        nation.Format.Font.Bold = true;
        nation.Format.Font.Size = 10.5;
        nation.Format.SpaceAfter = 1;
        var motto = section.AddParagraph("Độc lập – Tự do – Hạnh phúc");
        motto.Format.Alignment = ParagraphAlignment.Center;
        motto.Format.Font.Bold = true;
        motto.Format.Font.Size = 10;
        motto.Format.SpaceAfter = 2;
        var divider = section.AddParagraph("───────────────");
        divider.Format.Alignment = ParagraphAlignment.Center;
        divider.Format.Font.Size = 8;
        divider.Format.SpaceAfter = 14;
        var title = section.AddParagraph(model.Title);
        title.Format.Alignment = ParagraphAlignment.Center;
        title.Format.Font.Bold = true;
        title.Format.Font.Size = 15;
        title.Format.SpaceAfter = 4;
        section.AddParagraph("Số: " + model.Number).Format.Alignment = ParagraphAlignment.Center;
        foreach (var h in model.HeaderLines)
        {
            var p = section.AddParagraph(h);
            p.Format.Alignment = ParagraphAlignment.Center;
            p.Format.Font.Size = 9;
            p.Format.Font.Color = Colors.Gray;
        }

        void Heading(string h)
        {
            var p = section.AddParagraph(h);
            p.Format.Font.Bold = true;
            p.Format.Font.Size = 11;
            p.Format.SpaceBefore = 14;
            p.Format.SpaceAfter = 4;
            p.Format.KeepWithNext = true;
        }

        foreach (var party in model.Parties)
        {
            Heading(party.Heading);
            var t = section.AddTable();
            t.AddColumn(135);
            t.AddColumn(348);
            foreach (var row in party.Rows)
            {
                var r = t.AddRow();
                r.Cells[0].AddParagraph(row.Label).Format.Font.Color = Colors.Gray;
                r.Cells[1].AddParagraph(Blank(row.Value));
            }
        }

        foreach (var item in model.Sections)
        {
            Heading(item.Heading);
            foreach (var text in item.Paragraphs)
                section.AddParagraph(text);
            if (item.Table is { } table)
            {
                var t = section.AddTable();
                t.Borders.Width = 0.5;
                t.Borders.Color = Color.FromRgb(156, 163, 175);
                t.TopPadding = 5;
                t.BottomPadding = 5;
                t.LeftPadding = 6;
                t.RightPadding = 6;
                var sum = table.Widths.Sum();
                foreach (var w in table.Widths)
                    t.AddColumn(483d * w / sum);
                var h = t.AddRow();
                h.HeadingFormat = true;
                h.Format.Font.Bold = true;
                h.Format.Font.Size = 9;
                h.Borders.Top.Width = 0.75;
                h.Borders.Top.Color = Color.FromRgb(55, 65, 81);
                h.Borders.Bottom.Width = 0.75;
                h.Borders.Bottom.Color = Color.FromRgb(55, 65, 81);
                for (int i = 0; i < table.Headers.Count; i++)
                    h.Cells[i].AddParagraph(table.Headers[i]).Format.SpaceAfter = 0;
                foreach (var values in table.Rows)
                {
                    var r = t.AddRow();
                    r.Format.Font.Size = 9;
                    for (int i = 0; i < values.Count; i++)
                        r.Cells[i].AddParagraph(Blank(values[i])).Format.SpaceAfter = 0;
                }
            }
        }

        var signatures = section.AddTable();
        foreach (var _ in model.Signatures)
            signatures.AddColumn(483d / Math.Max(1, model.Signatures.Count));
        if (model.Signatures.Count > 0)
        {
            var r = signatures.AddRow();
            r.KeepWith = 0;
            for (int i = 0; i < model.Signatures.Count; i++)
            {
                var s = model.Signatures[i];
                var p = r.Cells[i].AddParagraph(s.Heading);
                p.Format.SpaceBefore = 28;
                p.Format.Alignment = ParagraphAlignment.Center;
                p.Format.Font.Bold = true;
                p.Format.Font.Size = 9.5;
                var isDirectorRight = i == model.Signatures.Count - 1;
                var hint = isDirectorRight ? "(Ký, ghi rõ họ tên và đóng dấu)" : "(Ký, ghi rõ họ tên)";
                var pHint = r.Cells[i].AddParagraph(hint);
                pHint.Format.Alignment = ParagraphAlignment.Center;
                pHint.Format.Font.Italic = true;
                pHint.Format.Font.Size = 8;
                pHint.Format.Font.Color = Colors.Gray;
                var footerLines = string.IsNullOrWhiteSpace(s.Name)
                    ? Blank(s.Position)
                    : Blank(s.Name) + "\n" + Blank(s.Position);
                var pName = r.Cells[i].AddParagraph(footerLines);
                pName.Format.SpaceBefore = 132;
                pName.Format.Alignment = ParagraphAlignment.Center;
                pName.Format.Font.Size = 9;
            }
        }

        var footer = section.Footers.Primary.AddParagraph();
        footer.Format.Font.Size = 8;
        footer.Format.Font.Color = Colors.Gray;
        footer.Format.TabStops.AddTabStop(483, TabAlignment.Right);
        footer.AddText(model.Footer + "\tTrang ");
        footer.AddPageField();
        var renderer = new PdfDocumentRenderer
        {
            Document = doc
        };
        renderer.RenderDocument();
        var pdf = renderer.PdfDocument;
        pdf.Info.CreationDate = model.IssuedAt.ToDateTimeUtc();
        pdf.Info.ModificationDate = model.IssuedAt.ToDateTimeUtc();
        pdf.Info.Creator = "PortFlow";
        if (model.Signatures.Count > 0 && pdf.PageCount > 0)
        {
            var lastInfos = renderer.DocumentRenderer?.FormattedDocument?.GetRenderInfos(pdf.PageCount);
            var sigInfo = lastInfos?.LastOrDefault(ri => ri.DocumentObject == signatures);
            if (sigInfo is not null)
            {
                var sigTop = sigInfo.LayoutInfo.ContentArea.Y.Point;
                var colWidth = 483.0 / Math.Max(1, model.Signatures.Count);
                var rightColCenter = 56.0 + colWidth * (model.Signatures.Count - 0.5);
                var sigX = rightColCenter - 76.0;
                var sigY = Math.Min(sigTop + 54.0, pdf.Pages[pdf.PageCount - 1].Height.Point - 188.0);
                pdf.Info.Keywords = $"SIG_POS:{sigX.ToString("F1", CultureInfo.InvariantCulture)},{sigY.ToString("F1", CultureInfo.InvariantCulture)}";
            }
        }
        if (model.Draft)
        {
            foreach (var page in pdf.Pages)
            {
                using var gfx = XGraphics.FromPdfPage(page, PdfSharp.Drawing.XGraphicsPdfPageOptions.Prepend);
                var state = gfx.Save();
                gfx.TranslateTransform(page.Width.Point / 2, page.Height.Point / 2);
                gfx.RotateTransform(-45);
                gfx.DrawString(Watermark, new XFont("Arial", 34, XFontStyleEx.Bold, new XPdfFontOptions(PdfSharp.Pdf.PdfFontEncoding.Unicode)), new XSolidBrush(XColor.FromArgb(31, 180, 30, 30)), new XPoint(0, 0), XStringFormats.Center);
                gfx.Restore(state);
            }
        }

        using var output = new MemoryStream();
        pdf.Save(output, false);
        return Normalize(output.ToArray(), model);
    }

    private static string Blank(string? s) => string.IsNullOrWhiteSpace(s) ? "—" : s;
    private static byte[] Normalize(byte[] bytes, PdfDocumentModel model)
    {
        // Equal-length replacements preserve xref offsets; make repeated renders stable despite random PDF IDs/font prefixes.
        var text = Encoding.Latin1.GetString(bytes);
        var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(model, JsonConfig.Options)));
        text = Regex.Replace(text, @"/ID\s*\[\s*<([A-Fa-f0-9]+)>\s*<([A-Fa-f0-9]+)>\s*\]", m => Regex.Replace(m.Value, @"<[A-Fa-f0-9]+>", n => "<" + string.Concat(Enumerable.Repeat(hash, (n.Length - 2 + hash.Length - 1) / hash.Length))[..(n.Length - 2)] + ">"));
        text = Regex.Replace(text, @"[A-Z]{6}\+(Arial(?:MT|-BoldMT|-ItalicMT|-BoldItalicMT|,Bold|,Italic|,BoldItalic)?|Liberation(?:#20)?Sans(?:-Regular|-Bold|-Italic|-BoldItalic|,Bold|,Italic|,BoldItalic)?|DejaVu(?:Sans(?:-Bold)?|#20Sans(?:,Bold)?))", m =>
        {
            var face = m.Groups[1].Value;
            var prefix = face.Contains("BoldItalic", StringComparison.OrdinalIgnoreCase) ? "PFBDIT"
                : face.Contains("Bold", StringComparison.OrdinalIgnoreCase) ? "PFBOLD"
                : face.Contains("Italic", StringComparison.OrdinalIgnoreCase) ? "PFITAL"
                : "PFREGU";
            return prefix + "+" + face;
        });
        text = Regex.Replace(text, @"uuid:[A-Fa-f0-9]{8}-[A-Fa-f0-9]{4}-[A-Fa-f0-9]{4}-[A-Fa-f0-9]{4}-[A-Fa-f0-9]{12}", "uuid:" + new Guid(Convert.FromHexString(hash[..32])).ToString());
        return Encoding.Latin1.GetBytes(text);
    }

    private sealed class EmbeddedFonts : IFontResolver
    {
        public FontResolverInfo ResolveTypeface(string familyName, bool bold, bool italic) => new(bold ? "PortFlow.Bold" : "PortFlow.Regular", false, italic);
        public byte[] GetFont(string faceName)
        {
            var a = typeof(PdfDocumentWriter).Assembly;
            var suffix = faceName.EndsWith("Bold") ? "DejaVuSans-Bold.ttf" : "DejaVuSans.ttf";
            using var stream = a.GetManifestResourceStream(a.GetManifestResourceNames().Single(n => n.EndsWith(suffix)))!;
            using var output = new MemoryStream();
            stream.CopyTo(output);
            return output.ToArray();
        }
    }
}
