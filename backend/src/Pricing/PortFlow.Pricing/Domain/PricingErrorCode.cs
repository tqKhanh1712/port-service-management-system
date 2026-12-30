using System.Net;

using PortFlow.Shared.Domain;

namespace PortFlow.Pricing.Domain;

public sealed record PricingErrorCode(string Code, HttpStatusCode Status, string Title) : IErrorCode
{
    public static readonly PricingErrorCode NotFound =
        new("PRC_NOT_FOUND", HttpStatusCode.NotFound, "Không tìm thấy dữ liệu bảng giá/dịch vụ.");

    public static readonly PricingErrorCode NotEditable =
        new("PRC_NOT_EDITABLE", HttpStatusCode.Conflict, "Chỉ được chỉnh sửa bảng giá ở trạng thái Nháp (DRAFT).");

    public static readonly PricingErrorCode InvalidTransition =
        new("PRC_INVALID_TRANSITION", HttpStatusCode.Conflict, "Chuyển trạng thái bảng giá không hợp lệ.");

    public static readonly PricingErrorCode EmptyLines =
        new("PRC_EMPTY_LINES", HttpStatusCode.UnprocessableEntity, "Bảng giá phải có ít nhất một dòng giá.");

    public static readonly PricingErrorCode ScopeTargetInvalid =
        new("PRC_SCOPE_TARGET_INVALID", HttpStatusCode.UnprocessableEntity, "Đối tượng áp dụng (Khách hàng/Hợp đồng) không tồn tại hoặc không hợp lệ.");

    public static readonly PricingErrorCode VersionNotLatest =
        new("PRC_VERSION_NOT_LATEST", HttpStatusCode.Conflict, "Chỉ được tạo phiên bản thay thế từ phiên bản mới nhất đã duyệt.");

    public static readonly PricingErrorCode NewVersionDateInvalid =
        new("PRC_NEW_VERSION_DATE_INVALID", HttpStatusCode.UnprocessableEntity, "Ngày bắt đầu phiên bản mới phải sau ngày bắt đầu và nằm trong kỳ của phiên bản trước.");

    public static readonly PricingErrorCode RetroactiveBilled =
        new("PRC_RETROACTIVE_BILLED", HttpStatusCode.Conflict, "Không được thay đổi giá trong kỳ đã dùng lập bảng thanh toán.");

    public static readonly PricingErrorCode NoPrice =
        new("PRC_NO_PRICE", HttpStatusCode.UnprocessableEntity, "Thiếu đơn giá trong kỳ thanh toán.");

    public static readonly PricingErrorCode AddendumNotReady =
        new("PRC_ADDENDUM_NOT_READY", HttpStatusCode.Conflict, "Phụ lục đổi giá chưa sẵn sàng để tính tiền.");

    public static readonly PricingErrorCode UsageConflict =
        new("PRC_USAGE_CONFLICT", HttpStatusCode.Conflict, "Mã chứng từ thanh toán đã được ghi nhận với kỳ hoặc dịch vụ khác.");

    public static readonly PricingErrorCode Overlap =
        new("PRC_OVERLAP", HttpStatusCode.Conflict, "Khoảng thời gian hiệu lực bị chồng lấn với bảng giá khác.");

    public static readonly PricingErrorCode VersionConflict =
        new("PRC_VERSION_CONFLICT", HttpStatusCode.Conflict, "Đã tồn tại phiên bản bảng giá khác đang chờ duyệt hoặc trùng số phiên bản.");

    public static readonly PricingErrorCode UsedInBilling =
        new("PRC_USED_IN_BILLING", HttpStatusCode.Conflict, "Bảng giá đã được dùng để lập bảng thanh toán, không thể chỉnh sửa.");

    public static readonly PricingErrorCode ServiceCodeDuplicate =
        new("PRC_SERVICE_CODE_DUPLICATE", HttpStatusCode.Conflict, "Mã nhóm hoặc mã dịch vụ đã tồn tại.");

    public static readonly PricingErrorCode ServiceInUse =
        new("PRC_SERVICE_IN_USE", HttpStatusCode.Conflict, "Dịch vụ đã được sử dụng, không thể đổi đơn vị tính.");

    public static readonly PricingErrorCode ScopeInvalid =
        new("PRC_SCOPE_INVALID", HttpStatusCode.UnprocessableEntity, "Phạm vi hoặc nhóm dịch vụ không hợp lệ.");

    public static readonly PricingErrorCode InvalidRange =
        new("PRC_INVALID_RANGE", HttpStatusCode.UnprocessableEntity, "Ngày bắt đầu hiệu lực không được lớn hơn ngày kết thúc.");

    public static readonly PricingErrorCode DuplicateLine =
        new("PRC_DUPLICATE_LINE", HttpStatusCode.UnprocessableEntity, "Không được có hai dòng trùng mã dịch vụ trong cùng bảng giá.");

    public static readonly PricingErrorCode LineUomMismatch =
        new("PRC_LINE_UOM_MISMATCH", HttpStatusCode.UnprocessableEntity, "Đơn vị tính của dòng không khớp với danh mục dịch vụ.");

    public static readonly PricingErrorCode ServiceInactive =
        new("PRC_SERVICE_INACTIVE", HttpStatusCode.UnprocessableEntity, "Dịch vụ đã ngưng sử dụng, không thể thêm vào bảng giá.");

    public static readonly PricingErrorCode ServiceNotInGroup =
        new("PRC_SERVICE_NOT_IN_GROUP", HttpStatusCode.UnprocessableEntity, "Dịch vụ không thuộc nhóm dịch vụ của bảng giá.");
}
