import type { AddendumType } from "../api/addenda";
import type { ContractStatus } from "../api/contracts";

export const EXTENSION_MAX_DAYS_BEFORE_EXPIRY = 90;
export const EXTENSION_MAX_DAYS_AFTER_EXPIRY = 30;

export interface Eligibility {
  allowed: boolean;
  reason?: string;
}

export function addendumEligibility(
  type: AddendumType,
  status: ContractStatus,
  daysToEnd: number,
): Eligibility {
  if (type === "EXTENSION") {
    if (status !== "ACTIVE" && status !== "EXPIRED")
      return { allowed: false, reason: "Chỉ gia hạn hợp đồng đã từng có hiệu lực." };
    // Use the business date, including when the lifecycle job has not updated status yet.
    return daysToEnd >= 0
      ? daysToEnd <= EXTENSION_MAX_DAYS_BEFORE_EXPIRY
        ? { allowed: true }
        : { allowed: false, reason: "Chỉ gia hạn khi hợp đồng còn tối đa 90 ngày." }
      : -daysToEnd <= EXTENSION_MAX_DAYS_AFTER_EXPIRY
        ? { allowed: true }
        : {
            allowed: false,
            reason: "Hợp đồng đã hết hạn quá 30 ngày. Có thể nhân bản để tạo hợp đồng mới.",
          };
  }
  return (status === "APPROVED" || status === "ACTIVE") && daysToEnd >= 0
    ? { allowed: true }
    : { allowed: false, reason: "Chỉ áp dụng cho hợp đồng đã duyệt hoặc đang có hiệu lực trong thời hạn." };
}
