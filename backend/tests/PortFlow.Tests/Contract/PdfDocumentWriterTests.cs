using System.Text;
using NodaTime;
using PdfSharp.Pdf.IO;
using PortFlow.Contract.Infrastructure.Pdf;

namespace PortFlow.Tests.Contract;
public sealed class PdfDocumentWriterTests
{
    [Theory, InlineData(true), InlineData(false)]
    public void UnicodePdfIsDeterministicAndMultipage(bool draft)
    {
        var writer = new PdfDocumentWriter();
        var model = new PdfDocumentModel("HỢP ĐỒNG DỊCH VỤ CẢNG", "HD-2026-0001", ["Phiên bản 1"], [new("BÊN A", [new("Tên đơn vị", "Công ty Cảng")])], Enumerable.Range(0, 70).Select(i => new Section("Điều " + i, ["Điều khoản thanh toán và dịch vụ cảng theo hợp đồng."])).ToList(), [new("ĐẠI DIỆN BÊN A", "Nguyễn Văn Cảng", "Giám đốc")], "PortFlow", draft, Instant.FromUtc(2026, 10, 23, 0, 0));
        var bytes = writer.Write(model);
        var again = writer.Write(model);
        Assert.Equal(bytes, again);
        Assert.StartsWith("%PDF-", Encoding.Latin1.GetString(bytes));
        using var pdf = PdfReader.Open(new MemoryStream(bytes), PdfDocumentOpenMode.Import);
        Assert.True(pdf.PageCount > 1);
    }
}
