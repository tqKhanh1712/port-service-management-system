import dayjs from "dayjs";

import { todayIso } from "@/shared/lib/format";
import type { AddendumType } from "../api/addenda";

export function effectiveDateError(
  type: AddendumType,
  effectiveFrom: string,
  contractFrom: string,
  contractTo: string,
  businessDate = todayIso(),
): string | undefined {
  if (effectiveFrom < businessDate)
    return "Ngày hiệu lực phụ lục không được trước ngày nghiệp vụ hiện tại.";
  if (type !== "EXTENSION" && (effectiveFrom < contractFrom || effectiveFrom > contractTo))
    return "Ngày hiệu lực phải nằm trong thời hạn hợp đồng.";
  if (
    type === "EXTENSION" &&
    contractTo >= businessDate &&
    effectiveFrom > dayjs(contractTo).add(1, "day").format("YYYY-MM-DD")
  )
    return "Gia hạn liên tục phải bắt đầu chậm nhất vào ngày kế tiếp ngày kết thúc hiện tại.";
  return undefined;
}

export function extensionEndError(
  newEnd: string,
  oldEnd: string,
  effectiveFrom: string,
  businessDate = todayIso(),
): string | undefined {
  if (newEnd <= oldEnd) return "Ngày kết thúc mới phải sau ngày kết thúc hiện tại.";
  if (newEnd < effectiveFrom || newEnd < businessDate)
    return "Ngày kết thúc mới không được trước ngày hiệu lực hoặc ngày nghiệp vụ hiện tại.";
  return undefined;
}
