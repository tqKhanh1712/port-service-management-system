using PortFlow.Shared.Domain;

namespace PortFlow.Contract.Domain;

public static class ContractSubmitValidator
{
    public static void Validate(Contract c, bool customerActive, int attachmentCount, IReadOnlySet<string> unknownServices, bool enforceDefaultContent = true)
    {
        if (!customerActive)
            throw new DomainException(ContractErrorCode.CTR_CUSTOMER_NOT_ACTIVE, "Khách hàng không tồn tại hoặc đang tạm ngưng. Hãy kiểm tra hồ sơ khách hàng trước khi gửi duyệt.");
        if (c.EffectiveFrom > c.EffectiveTo)
            throw new DomainException(ContractErrorCode.CTR_INVALID_DATE_RANGE);
        if (unknownServices.Count > 0)
            throw new DomainException(ContractErrorCode.CTR_UNKNOWN_SERVICE, $"Các mã dịch vụ sau không có trong danh mục hoặc đã ngừng sử dụng ({string.Join(", ", unknownServices)}).");
        if (c.Services.Count == 0)
            throw new DomainException(ContractErrorCode.CTR_REQUIRED_CONTENT_MISSING, "Bổ sung ít nhất một dịch vụ trước khi gửi duyệt.", new Dictionary<string, object?> { ["errors"] = new[] { new { field = "services", code = "REQUIRED", message = "Thêm ít nhất một dịch vụ" } } });
        if (enforceDefaultContent && attachmentCount == 0 && string.IsNullOrWhiteSpace(c.ServiceTerms))
            throw new DomainException(ContractErrorCode.CTR_ATTACHMENT_REQUIRED, "Bổ sung ít nhất một tệp đính kèm hoặc điều khoản dịch vụ.");
    }
}
