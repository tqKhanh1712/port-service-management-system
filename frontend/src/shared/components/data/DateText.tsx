import { Tooltip } from "antd";

import {
  formatDate,
  formatDateRange,
  formatDateTime,
  formatDateTimeWithSeconds,
  formatRelative,
} from "@/shared/lib/format";

export function DateText({ value }: { value: string | null | undefined }) {
  return <span style={{ whiteSpace: "nowrap" }}>{formatDate(value)}</span>;
}

export function DateRangeText({
  from,
  to,
}: {
  from: string | null | undefined;
  to: string | null | undefined;
}) {
  return <span style={{ whiteSpace: "nowrap" }}>{formatDateRange(from, to)}</span>;
}

export function RelativeTime({ value }: { value: string | null | undefined }) {
  if (!value) return <span>—</span>;
  return (
    <Tooltip title={formatDateTime(value)}>
      <span style={{ whiteSpace: "nowrap" }}>{formatRelative(value)}</span>
    </Tooltip>
  );
}

export function DateTimeText({
  value,
  showSeconds = false,
}: {
  value: string | null | undefined;
  showSeconds?: boolean;
}) {
  return (
    <span style={{ whiteSpace: "nowrap" }}>
      {showSeconds ? formatDateTimeWithSeconds(value) : formatDateTime(value)}
    </span>
  );
}
