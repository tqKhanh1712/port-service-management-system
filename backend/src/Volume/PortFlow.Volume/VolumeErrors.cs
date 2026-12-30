using System.Net;
using PortFlow.Shared.Domain;

namespace PortFlow.Volume;

public static class VolumeErrors
{
    private static ErrorCode Code(string name, HttpStatusCode status, string title) => new(name, status, title);

    public static readonly ErrorCode PeriodNotFound = Code("VOL_PERIOD_NOT_FOUND", HttpStatusCode.NotFound, "Không tìm thấy kỳ sản lượng.");
    public static readonly ErrorCode RecordNotFound = Code("VOL_RECORD_NOT_FOUND", HttpStatusCode.NotFound, "Không tìm thấy bản ghi sản lượng.");
    public static readonly ErrorCode ContractNotBillable = Code("VOL_CONTRACT_NOT_BILLABLE", HttpStatusCode.UnprocessableContent, "Hợp đồng chưa ở trạng thái hiệu lực.");
    public static readonly ErrorCode PeriodOutsideContract = Code("VOL_PERIOD_OUTSIDE_CONTRACT", HttpStatusCode.UnprocessableContent, "Khoảng thời gian kỳ sản lượng nằm ngoài hiệu lực hợp đồng.");
    public static readonly ErrorCode PeriodOverlap = Code("VOL_PERIOD_OVERLAP", HttpStatusCode.Conflict, "Khoảng thời gian bị trùng lặp với kỳ sản lượng khác của hợp đồng.");
    public static readonly ErrorCode PeriodLocked = Code("VOL_PERIOD_LOCKED", HttpStatusCode.Conflict, "Kỳ sản lượng đã khóa, không thể chỉnh sửa.");
    public static readonly ErrorCode InvalidTransition = Code("VOL_INVALID_TRANSITION", HttpStatusCode.Conflict, "Trạng thái kỳ sản lượng không cho phép thao tác này.");
    public static readonly ErrorCode PendingRecords = Code("VOL_PENDING_RECORDS", HttpStatusCode.Conflict, "Còn bản ghi chờ đối soát, vui lòng xác nhận toàn bộ trước khi khóa kỳ.");
    public static readonly ErrorCode PeriodHeld = Code("VOL_PERIOD_HELD_BY_BILLING", HttpStatusCode.Conflict, "Kỳ sản lượng đang được dùng trong bảng thanh toán, không thể mở lại.");
    public static readonly ErrorCode PeriodNotLocked = Code("VOL_PERIOD_NOT_LOCKED", HttpStatusCode.Conflict, "Kỳ sản lượng hiện chưa khóa.");
    public static readonly ErrorCode PeriodChanged = Code("VOL_PERIOD_CHANGED_SINCE_CALC", HttpStatusCode.Conflict, "Kỳ sản lượng đã thay đổi sau khi lập bảng tính.");
    public static readonly ErrorCode ReopenReasonRequired = Code("VOL_REOPEN_REASON_REQUIRED", HttpStatusCode.UnprocessableContent, "Vui lòng nhập lý do mở lại kỳ tối thiểu 10 ký tự.");
    public static readonly ErrorCode RecordInvalid = Code("VOL_RECORD_INVALID", HttpStatusCode.UnprocessableContent, "Dữ liệu bản ghi sản lượng không hợp lệ.");
    public static readonly ErrorCode UnknownService = Code("VOL_UNKNOWN_SERVICE", HttpStatusCode.UnprocessableContent, "Dịch vụ không tồn tại hoặc đã ngừng hoạt động.");
    public static readonly ErrorCode UomMismatch = Code("VOL_UOM_MISMATCH", HttpStatusCode.UnprocessableContent, "Đơn vị tính không khớp với danh mục dịch vụ.");
    public static readonly ErrorCode DateOutOfPeriod = Code("VOL_DATE_OUT_OF_PERIOD", HttpStatusCode.UnprocessableContent, "Ngày phát sinh nằm ngoài khoảng thời gian kỳ sản lượng.");
    public static readonly ErrorCode DuplicateReference = Code("VOL_DUPLICATE_REFERENCE", HttpStatusCode.Conflict, "Số tham chiếu bị trùng lặp trong đợt nhập.");
    public static readonly ErrorCode BatchTooLarge = Code("VOL_BATCH_TOO_LARGE", HttpStatusCode.RequestEntityTooLarge, "Số lượng bản ghi vượt quá giới hạn 2.000 dòng.");
    public static readonly ErrorCode VersionConflict = Code("VOL_RECORD_VERSION_CONFLICT", HttpStatusCode.Conflict, "Bản ghi vừa được người khác cập nhật.");
    public static readonly ErrorCode PeriodDeleteNotAllowed = Code("VOL_PERIOD_DELETE_NOT_ALLOWED", HttpStatusCode.Conflict, "Chỉ được xóa kỳ đang mở và chưa có dữ liệu.");
    public static readonly ErrorCode PeriodNotEmpty = Code("VOL_PERIOD_NOT_EMPTY", HttpStatusCode.Conflict, "Kỳ sản lượng đã có dữ liệu, không thể xóa.");
    public static readonly ErrorCode ImportDuplicateFile = Code("VOL_IMPORT_DUPLICATE_FILE", HttpStatusCode.Conflict, "Tệp này đã được nhập vào kỳ sản lượng trước đó.");
    public static readonly ErrorCode ImportNotValidated = Code("VOL_IMPORT_NOT_VALIDATED", HttpStatusCode.Conflict, "Chỉ đợt nhập đã kiểm tra hợp lệ mới được ghi vào kỳ.");
    public static readonly ErrorCode ImportNotFound = Code("VOL_IMPORT_NOT_FOUND", HttpStatusCode.NotFound, "Không tìm thấy đợt nhập dữ liệu.");
    public static readonly ErrorCode ImportAlreadyCommitted = Code("VOL_IMPORT_ALREADY_COMMITTED", HttpStatusCode.Conflict, "Đợt nhập đã ghi vào kỳ, không thể hủy.");
    public static readonly ErrorCode FileTooLarge = Code("VOL_FILE_TOO_LARGE", HttpStatusCode.RequestEntityTooLarge, "Tệp tải lên vượt quá dung lượng tối đa 10 MB.");
    public static readonly ErrorCode FileTypeNotAllowed = Code("VOL_FILE_TYPE_NOT_ALLOWED", HttpStatusCode.UnsupportedMediaType, "Chỉ hỗ trợ định dạng tệp CSV hoặc XLSX.");

    public static DomainException Exception(ErrorCode code, string? detail = null, IReadOnlyDictionary<string, object?>? args = null) =>
        new(code, detail ?? code.Title, args ?? new Dictionary<string, object?>());

    public static DomainException Invalid(string detail) => Exception(RecordInvalid, detail);
}
