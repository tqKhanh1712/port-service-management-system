import { Tag } from "antd";
import { statusLabel } from "@/shared/lib/statusLabels";

const fallbackLabels: Record<string, string> = {
  DRAFT: "Nháp",
  REVISION_REQUESTED: "Yêu cầu sửa",
  PAID: "Đã thanh toán",
  CANCELLED: "Đã hủy",
};

const tagColors: Record<string, string> = {
  CALCULATED: "default",
  RECONCILED: "cyan",
  SUBMITTED: "processing",
  UNDER_REVIEW: "processing",
  REVISION: "warning",
  REVISION_REQUESTED: "warning",
  APPROVED: "cyan",
  SIGNING: "processing",
  SIGNED: "success",
  ISSUED: "success",
  PAID: "success",
  REJECTED: "error",
  CANCELLED: "default",
};

export function CustomerPaymentStatus({ status }: { status: string }) {
  const fromShared = statusLabel("PAYMENT_SHEET", status);
  const label = fromShared !== status ? fromShared : (fallbackLabels[status] ?? status);
  return (
    <Tag color={tagColors[status]} data-status={status}>
      {label}
    </Tag>
  );
}
