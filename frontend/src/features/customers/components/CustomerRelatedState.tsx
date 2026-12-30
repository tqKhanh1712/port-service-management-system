import { Alert, Button } from "antd";
import type { CustomerSection, RelatedIssue } from "../api/customers";

const sectionLabels: Record<CustomerSection, string> = {
  contracts: "Hợp đồng",
  priceLists: "Bảng giá",
  paymentSheets: "Bảng thanh toán",
};

export function CustomerRelatedState({
  section,
  reason,
  retry,
  loading = false,
}: RelatedIssue & { retry(): void; loading?: boolean }) {
  const label = sectionLabels[section];
  const descriptions = {
    FORBIDDEN: `Bạn chưa có quyền xem ${label.toLowerCase()}.`,
    NOT_FOUND: "Không tìm thấy khách hàng hoặc bạn không còn quyền xem hồ sơ này.",
    TIMEOUT: `Tải ${label.toLowerCase()} mất quá nhiều thời gian. Các phần đã tải vẫn xem được.`,
    UNAVAILABLE: `Dữ liệu ${label.toLowerCase()} hiện chưa khả dụng. Bạn có thể thử lại sau.`,
  };
  return (
    <Alert
      showIcon
      type={reason === "FORBIDDEN" ? "info" : "warning"}
      title={reason === "FORBIDDEN" ? `Quyền xem: ${label}` : `Tạm thời không tải được: ${label}`}
      description={descriptions[reason]}
      action={
        reason !== "FORBIDDEN" && reason !== "NOT_FOUND" ? (
          <Button
            size="small"
            loading={loading}
            onClick={retry}
            aria-label={`Thử lại ${label.toLowerCase()}`}
          >
            Thử lại
          </Button>
        ) : undefined
      }
    />
  );
}
