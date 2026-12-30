import { BankOutlined } from "@ant-design/icons";

export function CustomerAvatar({ name, large = false }: { name: string; large?: boolean }) {
  const words = name.trim().split(/\s+/).slice(-2);
  const initials = words
    .map((word) => word[0])
    .join("")
    .toLocaleUpperCase("vi");
  const tone = [...name].reduce((sum, char) => sum + char.charCodeAt(0), 0) % 4;
  return (
    <span
      aria-hidden="true"
      className={`cus-avatar cus-avatar--${tone}${large ? " cus-avatar--large" : ""}`}
    >
      {initials || <BankOutlined />}
    </span>
  );
}

export function CustomerBadge({ status }: { status: string }) {
  return (
    <span
      className={`cus-badge ${status === "ACTIVE" ? "cus-badge--active" : "cus-badge--suspended"}`}
    >
      <span />
      {status === "ACTIVE" ? "Hoạt động" : "Tạm ngưng"}
    </span>
  );
}
