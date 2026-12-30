using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using PortFlow.Shared.Audit;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Security;

namespace PortFlow.Volume;

public sealed record VolumeImportError(int Row, string Column, string Code, string Message, string? Raw = null);
public sealed record VolumeImportResponse(Guid Id, Guid PeriodId, string FileName, string Sha256, VolumeImportStatus Status,
    int TotalRows, int ErrorRows, IReadOnlyList<VolumeImportError> Errors, DateTimeOffset CreatedAt, DateTimeOffset? CommittedAt);

public sealed class VolumeImportService(
    VolumeDbContext db,
    ITransactionRunner tx,
    IServiceCatalogQuery catalog,
    IAuditAppender audit,
    VolumeContractRecords eligibility,
    ICurrentUserProvider users)
{
    private const long MaxFileBytes = 10L * 1024 * 1024;
    private const int MaxRows = 20_000;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<VolumeImportResponse> ValidateAsync(Guid periodId, IFormFile? file, Guid? actorId, CancellationToken ct)
    {
        if (file is null || file.Length == 0) throw VolumeErrors.Invalid("Vui lòng chọn tệp CSV hoặc XLSX hợp lệ.");
        if (file.Length > MaxFileBytes) throw VolumeErrors.Exception(VolumeErrors.FileTooLarge);
        var fileName = Path.GetFileName(file.FileName);
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        if (extension is not (".csv" or ".xlsx"))
            throw VolumeErrors.Exception(VolumeErrors.FileTypeNotAllowed);

        await using var input = file.OpenReadStream();
        using var memory = new MemoryStream((int)Math.Min(file.Length, MaxFileBytes));
        await input.CopyToAsync(memory, ct);
        var bytes = memory.ToArray();
        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var rows = extension == ".csv" ? ParseCsv(bytes) : ParseXlsx(bytes);
        if (rows.Count > MaxRows) throw VolumeErrors.Exception(VolumeErrors.BatchTooLarge, $"Tệp nhập vượt quá giới hạn {MaxRows:N0} dòng.");

        var period = await db.Periods.AsNoTracking().SingleOrDefaultAsync(x => x.Id == periodId, ct)
            ?? throw VolumeErrors.Exception(VolumeErrors.PeriodNotFound);
        if (!period.CanEdit) throw VolumeErrors.Exception(VolumeErrors.PeriodLocked);
        var duplicateImportExists = await db.ImportBatches.AnyAsync(x =>
            x.PeriodId == periodId && x.Sha256 == hash &&
            (x.Status == VolumeImportStatus.VALIDATED ||
             (x.Status == VolumeImportStatus.COMMITTED && db.Records.Any(record => record.ImportBatchId == x.Id))), ct);
        if (duplicateImportExists)
            throw VolumeErrors.Exception(VolumeErrors.ImportDuplicateFile);

        var eligible = await eligibility.LoadAsync(period, ct);
        var errors = new List<VolumeImportError>();
        var staged = new List<RecordRequest>();
        var references = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < rows.Count; index++)
        {
            var rowNumber = index + 2;
            var fields = rows[index];
            string Read(string name) => fields.GetValueOrDefault(name)?.Trim() ?? "";
            var serviceCode = Read("serviceCode");
            var rawDate = Read("occurredOn");
            var rawQuantity = Read("quantity");
            var rawCustomerQty = Read("customerReportedQuantity");
            var suppliedUom = Read("uom");
            var reference = Read("reference");
            var note = Read("note");
            var rowErrors = new List<VolumeImportError>();

            if (serviceCode.Length == 0)
                rowErrors.Add(new(rowNumber, "serviceCode", "VOL_UNKNOWN_SERVICE", "Thiếu mã dịch vụ."));
            var expectedUom = serviceCode.Length == 0 ? null : await catalog.GetUomAsync(serviceCode, ct);
            if (serviceCode.Length > 0 && expectedUom is null)
                rowErrors.Add(new(rowNumber, "serviceCode", "VOL_UNKNOWN_SERVICE", "Mã dịch vụ không tồn tại hoặc đã ngừng hoạt động.", serviceCode));
            else if (expectedUom is not null && !string.Equals(expectedUom, suppliedUom, StringComparison.OrdinalIgnoreCase))
                rowErrors.Add(new(rowNumber, "uom", "VOL_UOM_MISMATCH", $"Đơn vị tính không khớp (yêu cầu: {expectedUom}).", suppliedUom));

            if (!TryDate(rawDate, out var occurredOn))
                rowErrors.Add(new(rowNumber, "occurredOn", "VOL_DATE_INVALID", "Ngày phát sinh phải đúng định dạng YYYY-MM-DD hoặc ngày Excel.", rawDate));
            else if (occurredOn < period.PeriodFrom || occurredOn > period.PeriodTo)
                rowErrors.Add(new(rowNumber, "occurredOn", "VOL_DATE_OUT_OF_PERIOD",
                    $"Ngày phát sinh phải nằm trong kỳ từ {period.PeriodFrom:dd/MM/yyyy} đến {period.PeriodTo:dd/MM/yyyy}.", rawDate));
            else if (!eligible.DateIsActive(occurredOn))
                rowErrors.Add(new(rowNumber, "occurredOn", "VOL_DATE_OUT_OF_PERIOD", "Ngày này nằm ngoài hiệu lực hợp đồng.", rawDate));
            else if (expectedUom is not null && !eligible.ServiceApplies(serviceCode, occurredOn))
                rowErrors.Add(new(rowNumber, "serviceCode", "VOL_UNKNOWN_SERVICE", "Dịch vụ chưa thuộc hợp đồng vào ngày này.", serviceCode));

            const NumberStyles decimalStyles = NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite | NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
            if (!decimal.TryParse(rawQuantity, decimalStyles, CultureInfo.InvariantCulture, out var quantity)
                || quantity <= 0 || decimal.Round(quantity, 3) != quantity)
                rowErrors.Add(new(rowNumber, "quantity", "VOL_QUANTITY_INVALID", "Số lượng phải lớn hơn 0, dùng dấu chấm thập phân (.) và tối đa 3 chữ số lẻ.", rawQuantity));
            else if (expectedUom is not null && VolumeRecord.RequiresIntegerQuantity(expectedUom) && decimal.Truncate(quantity) != quantity)
                rowErrors.Add(new(rowNumber, "quantity", "VOL_QUANTITY_INVALID", $"Dịch vụ có đơn vị tính {expectedUom} bắt buộc nhập số nguyên dương, không được nhập số thập phân.", rawQuantity));

            decimal? customerQty = null;
            if (rawCustomerQty.Length > 0)
            {
                if (!decimal.TryParse(rawCustomerQty, decimalStyles, CultureInfo.InvariantCulture, out var parsedCustomerQty)
                    || parsedCustomerQty < 0 || decimal.Round(parsedCustomerQty, 3) != parsedCustomerQty)
                    rowErrors.Add(new(rowNumber, "customerReportedQuantity", "VOL_QUANTITY_INVALID", "Sản lượng khách hàng báo phải không âm và tối đa 3 chữ số lẻ.", rawCustomerQty));
                else if (expectedUom is not null && VolumeRecord.RequiresIntegerQuantity(expectedUom) && decimal.Truncate(parsedCustomerQty) != parsedCustomerQty)
                    rowErrors.Add(new(rowNumber, "customerReportedQuantity", "VOL_QUANTITY_INVALID", $"Sản lượng khách hàng báo cho đơn vị tính {expectedUom} bắt buộc là số nguyên.", rawCustomerQty));
                else
                    customerQty = parsedCustomerQty;
            }

            if (reference.Length > 0 && !references.Add(reference))
                rowErrors.Add(new(rowNumber, "reference", "VOL_DUPLICATE_REFERENCE", "Số tham chiếu bị trùng lặp trong cùng tệp nhập.", reference));

            errors.AddRange(rowErrors);
            if (rowErrors.Count == 0)
                staged.Add(new(serviceCode, occurredOn, quantity, expectedUom!, VolumeRecordSource.IMPORT, null,
                    reference.Length == 0 ? null : reference, VolumeRecordStatus.PENDING_RECONCILE, note.Length == 0 ? null : note, CustomerReportedQuantity: customerQty));
        }

        var batch = new VolumeImportBatch(Guid.NewGuid(), periodId, fileName, hash, actorId, rows.Count,
            errors.Select(x => x.Row).Distinct().Count(), JsonSerializer.Serialize(errors, JsonOptions),
            errors.Count == 0 ? JsonSerializer.Serialize(staged, JsonOptions) : null);
        db.ImportBatches.Add(batch);
        await db.SaveChangesAsync(ct);
        return Map(batch);
    }

    public async Task<VolumeImportResponse> GetAsync(Guid batchId, CancellationToken ct)
    {
        var batch = await db.ImportBatches.AsNoTracking().SingleOrDefaultAsync(x => x.Id == batchId, ct)
            ?? throw VolumeErrors.Exception(VolumeErrors.ImportNotFound, "Không tìm thấy đợt nhập dữ liệu.");
        return Map(batch);
    }

    public Task<BatchResult> CommitAsync(Guid batchId, Guid? actorId, CancellationToken ct) => tx.ExecuteAsync(async token =>
    {
        var batch = await db.ImportBatches.FromSqlInterpolated($"SELECT * FROM volume.import_batch WHERE id = {batchId} FOR UPDATE")
            .SingleOrDefaultAsync(token) ?? throw VolumeErrors.Exception(VolumeErrors.ImportNotFound, "Không tìm thấy đợt nhập dữ liệu.");
        if (batch.Status != VolumeImportStatus.VALIDATED || batch.StagedRows is null)
            throw VolumeErrors.Exception(VolumeErrors.ImportNotValidated);
        var period = await db.Periods.FromSqlInterpolated($"SELECT * FROM volume.volume_period WHERE id = {batch.PeriodId} FOR SHARE")
            .SingleOrDefaultAsync(token) ?? throw VolumeErrors.Exception(VolumeErrors.PeriodNotFound);
        if (!period.CanEdit) throw VolumeErrors.Exception(VolumeErrors.PeriodLocked);

        var records = JsonSerializer.Deserialize<List<RecordRequest>>(batch.StagedRows, JsonOptions) ?? [];
        var eligible = await eligibility.LoadAsync(period, token);
        var user = users.Current();
        var inserted = 0;
        var updated = 0;
        var requestRecordsToAdd = new List<VolumeRecord>();
        var actualRecordsToAdd = new List<VolumeRecord>();
        foreach (var request in records)
        {
            eligible.Require(request.OccurredOn, request.ServiceCode);
            var expectedUom = await catalog.GetUomAsync(request.ServiceCode, token);
            if (expectedUom is null) throw VolumeErrors.Exception(VolumeErrors.UnknownService);
            if (!string.Equals(expectedUom, request.Uom, StringComparison.OrdinalIgnoreCase))
                throw VolumeErrors.Exception(VolumeErrors.UomMismatch);
            var existing = request.Reference is null ? null : await db.Records.SingleOrDefaultAsync(x =>
                x.PeriodId == batch.PeriodId && x.Source == VolumeRecordSource.IMPORT && x.Reference == request.Reference, token);
            if (existing is not null)
            {
                existing.Update(request.ServiceCode, request.OccurredOn, request.Quantity, expectedUom, request.Status, request.Note, request.CustomerReportedQuantity);
                if (existing.ParentRecordId is { } parentId && request.CustomerReportedQuantity is > 0)
                {
                    var parent = await db.Records.SingleOrDefaultAsync(x => x.Id == parentId, token);
                    parent?.Update(request.ServiceCode, request.OccurredOn, request.CustomerReportedQuantity.Value, expectedUom, request.Status, request.Note);
                }
                updated++;
            }
            else
            {
                Guid? parentRecordId = null;
                if (request.CustomerReportedQuantity is > 0)
                {
                    var reqId = Guid.NewGuid();
                    requestRecordsToAdd.Add(new VolumeRecord(
                        reqId,
                        batch.PeriodId,
                        request.ServiceCode,
                        request.OccurredOn,
                        request.CustomerReportedQuantity.Value,
                        expectedUom,
                        VolumeRecordSource.MANUAL,
                        null,
                        null,
                        request.Status,
                        request.Note,
                        VolumeRecordKind.REQUEST,
                        null,
                        user.Id,
                        user.FullName));
                    parentRecordId = reqId;
                }

                actualRecordsToAdd.Add(new VolumeRecord(
                    Guid.NewGuid(),
                    batch.PeriodId,
                    request.ServiceCode,
                    request.OccurredOn,
                    request.Quantity,
                    expectedUom,
                    VolumeRecordSource.IMPORT,
                    batch.Id,
                    request.Reference,
                    request.Status,
                    request.Note,
                    VolumeRecordKind.ACTUAL,
                    parentRecordId,
                    user.Id,
                    user.FullName,
                    request.CustomerReportedQuantity));
                inserted++;
            }
        }

        if (requestRecordsToAdd.Count > 0)
        {
            db.Records.AddRange(requestRecordsToAdd);
            await db.SaveChangesAsync(token);
        }
        if (actualRecordsToAdd.Count > 0)
        {
            db.Records.AddRange(actualRecordsToAdd);
        }

        batch.Commit(DateTimeOffset.UtcNow);
        if (inserted > 0 || updated > 0) period.ClearSignature();
        await db.SaveChangesAsync(token);
        await audit.AppendAsync(new(AuditKind.BUSINESS, user.Id, user.FullName, "VOLUME_IMPORT", batch.Id,
            "VOLUME_PERIOD", batch.PeriodId, "IMPORT_COMMITTED", Payload: new { inserted, updated, batch.Sha256 }), token);
        return new BatchResult(inserted, updated);
    }, ct);

    public Task DiscardAsync(Guid batchId, Guid? actorId, CancellationToken ct) => tx.ExecuteAsync(async token =>
    {
        var batch = await db.ImportBatches.FromSqlInterpolated($"SELECT * FROM volume.import_batch WHERE id = {batchId} FOR UPDATE")
            .SingleOrDefaultAsync(token) ?? throw VolumeErrors.Exception(VolumeErrors.ImportNotFound, "Không tìm thấy đợt nhập dữ liệu.");
        batch.Discard();
        await db.SaveChangesAsync(token);
        var user = users.Current();
        await audit.AppendAsync(new(AuditKind.BUSINESS, user.Id, user.FullName, "VOLUME_IMPORT", batch.Id,
            "VOLUME_PERIOD", batch.PeriodId, "IMPORT_DISCARDED"), token);
    }, ct);

    private static VolumeImportResponse Map(VolumeImportBatch batch) => new(batch.Id, batch.PeriodId, batch.FileName,
        batch.Sha256, batch.Status, batch.TotalRows, batch.ErrorRows,
        JsonSerializer.Deserialize<IReadOnlyList<VolumeImportError>>(batch.Errors, JsonOptions) ?? [], batch.CreatedAt, batch.CommittedAt);

    private static bool TryDate(string value, out DateOnly date)
    {
        if (DateOnly.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out date)) return true;
        if (double.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var serial) && serial is >= 1 and <= 2_958_465)
        {
            date = DateOnly.FromDateTime(DateTime.FromOADate(serial));
            return true;
        }
        date = default;
        return false;
    }

    private static List<Dictionary<string, string>> ParseCsv(byte[] content)
    {
        using var reader = new StreamReader(new MemoryStream(content), new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
        var text = reader.ReadToEnd();
        var rows = ParseCsvRows(text);
        if (rows.Count == 0) return [];
        return MapRows(rows);
    }

    private static List<Dictionary<string, string>> ParseXlsx(byte[] content)
    {
        using var archive = new ZipArchive(new MemoryStream(content), ZipArchiveMode.Read);
        var sharedStrings = new List<string>();
        if (archive.GetEntry("xl/sharedStrings.xml") is { } stringsEntry)
        {
            using var stream = stringsEntry.Open();
            var doc = XDocument.Load(stream);
            sharedStrings = doc.Root?.Elements().Select(x => string.Concat(x.Descendants().Where(d => d.Name.LocalName == "t").Select(d => d.Value))).ToList() ?? [];
        }

        var sheetEntry = archive.GetEntry("xl/worksheets/sheet1.xml")
            ?? archive.Entries.FirstOrDefault(x => x.FullName.StartsWith("xl/worksheets/sheet", StringComparison.Ordinal) && x.FullName.EndsWith(".xml", StringComparison.Ordinal))
            ?? throw VolumeErrors.Invalid("The XLSX workbook has no worksheet");
        using var sheetStream = sheetEntry.Open();
        var sheet = XDocument.Load(sheetStream);
        var rows = new List<List<string>>();
        foreach (var row in sheet.Descendants().Where(x => x.Name.LocalName == "row"))
        {
            var values = new List<string>();
            foreach (var cell in row.Elements().Where(x => x.Name.LocalName == "c"))
            {
                var reference = cell.Attribute("r")?.Value ?? "";
                var index = ColumnIndex(reference);
                while (values.Count <= index) values.Add("");
                var type = cell.Attribute("t")?.Value;
                var raw = cell.Elements().FirstOrDefault(x => x.Name.LocalName == "v")?.Value ??
                          string.Concat(cell.Descendants().Where(x => x.Name.LocalName == "t").Select(x => x.Value));
                values[index] = type == "s" && int.TryParse(raw, out var sharedIndex) && sharedIndex < sharedStrings.Count
                    ? sharedStrings[sharedIndex]
                    : raw;
            }
            rows.Add(values);
        }
        return MapRows(rows);
    }

    private static List<List<string>> ParseCsvRows(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (quoted)
            {
                if (ch == '"' && i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                else if (ch == '"') quoted = false;
                else field.Append(ch);
            }
            else if (ch == '"' && field.Length == 0) quoted = true;
            else if (ch == ',') { row.Add(field.ToString()); field.Clear(); }
            else if (ch is '\r' or '\n')
            {
                if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(field.ToString()); field.Clear();
                if (row.Any(x => x.Length > 0)) rows.Add(row);
                row = [];
            }
            else field.Append(ch);
        }
        if (quoted) throw VolumeErrors.Invalid("CSV has an unclosed quoted field");
        if (field.Length > 0 || row.Count > 0) { row.Add(field.ToString()); rows.Add(row); }
        return rows.Select(x => x.Select(value => value.TrimStart('\uFEFF')).ToList()).ToList();
    }

    private static List<Dictionary<string, string>> MapRows(List<List<string>> rows)
    {
        if (rows.Count < 2) return [];
        var headers = rows[0].Select(NormalizeHeader).ToArray();
        var required = new[] { "serviceCode", "occurredOn", "quantity", "uom" };
        if (required.Any(x => !headers.Contains(x)))
            throw VolumeErrors.Invalid("Required CSV/XLSX columns: serviceCode, occurredOn, quantity, uom");
        var mapped = new List<Dictionary<string, string>>();
        foreach (var values in rows.Skip(1))
        {
            if (values.All(string.IsNullOrWhiteSpace)) continue;
            var item = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < headers.Length; i++)
                if (headers[i].Length > 0) item[headers[i]] = i < values.Count ? values[i] : "";
            mapped.Add(item);
        }
        return mapped;
    }

    private static string NormalizeHeader(string value) => value.Trim().Replace("_", "", StringComparison.Ordinal).ToLowerInvariant() switch
    {
        "servicecode" or "service" => "serviceCode",
        "occurredon" or "date" => "occurredOn",
        "quantity" or "qty" => "quantity",
        "customerreportedquantity" or "customerquantity" or "customerqty" or "khachhangbao" => "customerReportedQuantity",
        "uom" or "unit" => "uom",
        "reference" or "ref" => "reference",
        "note" or "description" => "note",
        _ => "",
    };

    private static int ColumnIndex(string cellReference)
    {
        var value = 0;
        foreach (var ch in cellReference.TakeWhile(char.IsLetter)) value = value * 26 + char.ToUpperInvariant(ch) - 'A' + 1;
        return Math.Max(0, value - 1);
    }
}

