import { statusLabel, type StatusKind } from "@/shared/lib/statusLabels";
import type { AuditKind } from "../api/audit";

const actionLabels: Record<string, string> = {
  // Volume
  PERIOD_CREATED: "Tạo kỳ sản lượng",
  PERIOD_LOCKED: "Khóa kỳ sản lượng",
  PERIOD_SIGNED: "Ký xác nhận kỳ sản lượng",
  PERIOD_REOPENED: "Mở lại kỳ sản lượng",
  PERIOD_DELETED: "Xóa kỳ sản lượng",
  RECORD_REQUESTED: "Ghi nhận sản lượng KH yêu cầu",
  RECORD_ACTUAL_LINKED: "Ghi nhận sản lượng thực tế",
  RECORDS_BATCH_UPSERTED: "Cập nhật dữ liệu sản lượng",
  RECORD_UPDATED: "Cập nhật dòng sản lượng",
  RECORD_DELETED: "Xóa dòng sản lượng",
  RECORD_CONFIRMED: "Xác nhận sản lượng",
  RECORDS_CONFIRMED: "Xác nhận sản lượng",
  HOLD: "Giữ kỳ phục vụ thanh toán",
  HOLD_ACQUIRED: "Giữ kỳ phục vụ thanh toán",
  HOLD_RELEASED: "Nhả giữ kỳ sản lượng",
  IMPORT_COMMITTED: "Hoàn tất nhập dữ liệu sản lượng",
  IMPORT_DISCARDED: "Hủy đợt nhập sản lượng",
  // Billing
  CREATED: "Lập bảng thanh toán",
  SOURCE_CORRECTION_REQUESTED: "Ghi nhận sai lệch nguồn",
  RECALCULATED: "Tính lại bảng thanh toán",
  RECONCILED: "Xác nhận đối soát",
  SUBMITTED: "Trình duyệt",
  UNDER_REVIEW: "Đang rà soát / phê duyệt",
  APPROVED: "Phê duyệt hoàn tất",
  REJECTED: "Từ chối hồ sơ",
  REVISION: "Yêu cầu chỉnh sửa",
  SIGNING: "Bắt đầu phiên ký điện tử",
  SIGNED: "Ký điện tử hoàn tất",
  SIGNING_FAILED: "Ký điện tử thất bại / hủy",
  ISSUED: "Phát hành bảng thanh toán",
  ADJUSTMENT_CREATED: "Tạo bảng điều chỉnh",
  ADJUSTMENT_LINE_ADDED: "Thêm dòng điều chỉnh",
  // Hợp đồng, phụ lục & Ký điện tử
  CONTRACT_CREATED: "Tạo hợp đồng nháp",
  CONTRACT_UPDATED: "Cập nhật hợp đồng",
  CONTRACT_METADATA_UPDATED: "Cập nhật thông tin hợp đồng",
  CONTRACT_DELETED: "Xóa hợp đồng nháp",
  CONTRACT_CLONED: "Nhân bản hợp đồng",
  CONTRACT_SUBMITTED: "Trình duyệt hợp đồng",
  CONTRACT_APPROVED: "Phê duyệt hợp đồng",
  CONTRACT_ACTIVATED: "Hợp đồng bắt đầu có hiệu lực",
  CONTRACT_CANCELLED: "Hủy hợp đồng",
  CONTRACT_EXPIRED: "Hợp đồng hết hạn",
  ADDENDUM_CREATED: "Tạo phụ lục nháp",
  ADDENDUM_UPDATED: "Cập nhật phụ lục",
  ADDENDUM_SUBMITTED: "Trình duyệt phụ lục",
  ADDENDUM_APPROVED: "Phê duyệt phụ lục",
  ADDENDUM_EFFECTIVE: "Áp dụng phụ lục",
  ADDENDUM_CANCELLED: "Hủy phụ lục",
  SIGNING_STARTED: "Bắt đầu phiên ký điện tử",
  SIGNING_COMPLETED: "Ký điện tử hoàn tất",
  SIGNING_RETRY_REQUIRED: "Phiên ký cần xử lý lại",
  SIGNING_CANCELLED: "Hủy phiên ký",
  SIGNING_MANUAL_RETRY: "Thử ký lại thủ công",
  SIGNING_OTP_REQUESTED: "Gửi mã OTP xác thực ký",
  SIGNING_OTP_VERIFIED: "Xác thực mã OTP ký thành công",
  REVIEW_NOTE_ADDED: "Thêm ghi chú điều khoản",
  REVIEW_NOTE_RESOLVED: "Đánh dấu đã sửa ghi chú",
  REVIEW_NOTE_REOPENED: "Mở lại ghi chú điều khoản",
  DRAFT_FILES_CLEANED: "Dọn tệp nháp thừa khi chốt bản chính",
  // Pricing & Catalog
  PRICE_LIST_CREATED: "Tạo bảng giá nháp",
  PRICE_LIST_CREATED_FROM_ADDENDUM: "Tạo bảng giá từ phụ lục",
  PRICE_LIST_HEADER_UPDATED: "Cập nhật thông tin bảng giá",
  PRICE_LIST_LINES_REPLACED: "Cập nhật dòng giá",
  PRICE_LIST_VERSION_CREATED: "Tạo phiên bản bảng giá mới",
  PRICE_LIST_SUBMITTED: "Gửi duyệt bảng giá",
  PRICE_LIST_APPROVED_FROM_ADDENDUM: "Phê duyệt bảng giá qua phụ lục",
  PRICE_LIST_EFFECTIVE: "Bảng giá bắt đầu hiệu lực",
  PRICE_LIST_SUPERSEDED: "Bảng giá bị thay thế",
  PRICE_LIST_EXPIRED: "Bảng giá hết hiệu lực",
  PRICE_LIST_REJECTED: "Bảng giá bị từ chối",
  PRICE_LIST_REVISED: "Mở sửa lại bảng giá",
  PRICE_LIST_CANCELLED: "Hủy bảng giá nháp",
  PRICE_LIST_VALIDITY_SHORTENED: "Rút ngắn hiệu lực bảng giá",
  PRICE_LIST_BILLING_USED: "Dùng bảng giá lập thanh toán",
  SERVICE_GROUP_CREATED: "Tạo nhóm dịch vụ",
  SERVICE_CREATED: "Tạo dịch vụ",
  SERVICE_UPDATED: "Cập nhật dịch vụ",
  SERVICE_DEACTIVATED: "Ngưng sử dụng dịch vụ",
  // Khách hàng
  CUSTOMER_CREATED: "Tạo khách hàng",
  CUSTOMER_UPDATED: "Cập nhật khách hàng",
  CUSTOMER_SUSPENDED: "Tạm ngưng khách hàng",
  CUSTOMER_REACTIVATED: "Kích hoạt lại khách hàng",
  // Chung, Workflow & Bảo mật
  ATTEMPT_DENIED: "Truy cập bị từ chối",
  ENTITY_UPDATE: "Cập nhật thông tin",
  ENTITY_INSERT: "Tạo mới bản ghi",
  ENTITY_DELETE: "Xóa bản ghi",
  EXPORTED: "Xuất nhật ký CSV",
  DOCUMENT_APPROVED: "Phê duyệt hồ sơ",
  DOCUMENT_REJECTED: "Từ chối hồ sơ",
  REVISION_REQUESTED: "Yêu cầu chỉnh sửa",
  STEP_ASSIGNED: "Giao bước phê duyệt",
  STEP_APPROVED: "Phê duyệt bước",
  STEP_REJECTED: "Từ chối bước",
  WORKFLOW_CANCELLED: "Hủy luồng duyệt",
  SUSPENDED: "Tạm ngưng",
  REACTIVATED: "Kích hoạt lại",
};

const entityTypeLabels: Record<string, string> = {
  VOLUME_PERIOD: "Kỳ sản lượng",
  VOLUME_RECORD: "Dòng sản lượng",
  CONTRACT: "Hợp đồng",
  ADDENDUM: "Phụ lục hợp đồng",
  PRICE_LIST: "Bảng giá",
  SERVICE_GROUP: "Nhóm dịch vụ",
  SERVICE: "Dịch vụ",
  CUSTOMER: "Khách hàng",
  PAYMENT_SHEET: "Bảng thanh toán",
  SIGNING_SESSION: "Phiên ký điện tử",
  SIGNING_OTP: "Xác thực OTP ký",
  REVIEW_NOTE: "Ghi chú điều khoản",
  WORKFLOW_INSTANCE: "Phiên phê duyệt",
  USER: "Người dùng",
  VOLUME_IMPORT: "Đợt nhập sản lượng",
  BILLING_HOLD: "Giữ kỳ thanh toán",
  WORKFLOW_STEP: "Bước phê duyệt",
  HTTP_REQUEST: "Yêu cầu bị từ chối",
  AuditExport: "Lần xuất audit",
  AUDIT_QUERY: "Tra cứu audit",
};

const fieldLabels: Record<string, string> = {
  status: "Trạng thái",
  Status: "Trạng thái",
  periodFrom: "Từ ngày",
  PeriodFrom: "Từ ngày",
  periodTo: "Đến ngày",
  PeriodTo: "Đến ngày",
  contractId: "Mã hợp đồng",
  ContractId: "Mã hợp đồng",
  notes: "Ghi chú",
  Notes: "Ghi chú",
  lockSeq: "Số lần khóa",
  LockSeq: "Số lần khóa",
  volumeLockSeq: "Lần khóa sản lượng",
  VolumeLockSeq: "Lần khóa sản lượng",
  reopenReason: "Lý do mở lại",
  ReopenReason: "Lý do mở lại",
  quantity: "Sản lượng",
  Quantity: "Sản lượng",
  serviceCode: "Mã dịch vụ",
  ServiceCode: "Mã dịch vụ",
  occurredOn: "Ngày phát sinh",
  OccurredOn: "Ngày phát sinh",
  uom: "Đơn vị tính",
  Uom: "Đơn vị tính",
  subtotal: "Thành tiền trước thuế",
  Subtotal: "Thành tiền trước thuế",
  taxTotal: "Tiền thuế",
  TaxTotal: "Tiền thuế",
  grandTotal: "Tổng thanh toán",
  GrandTotal: "Tổng thanh toán",
  priceUsageId: "Mã ảnh chụp bảng giá",
  PriceUsageId: "Mã ảnh chụp bảng giá",
  lines: "Danh sách dòng phí",
  Lines: "Danh sách dòng phí",
  originalId: "Bảng gốc tham chiếu",
  OriginalId: "Bảng gốc tham chiếu",
  effect: "Hướng điều chỉnh",
  Effect: "Hướng điều chỉnh",
};

const kindLabels: Record<AuditKind, string> = {
  BUSINESS: "Nghiệp vụ",
  TECHNICAL: "Hệ thống / Dữ liệu",
  SECURITY: "An ninh & Quyền",
};

const kindColors: Record<AuditKind, string> = {
  BUSINESS: "blue",
  TECHNICAL: "default",
  SECURITY: "volcano",
};

const extraStatusLabels: Record<string, string> = {
  OPEN: "Đang mở",
  LOCKED: "Đã khóa",
  REOPENED: "Đã mở lại",
  PENDING_RECONCILE: "Chờ đối soát",
  CONFIRMED: "Đã xác nhận",
};

const ENTITY_TO_STATUS_KIND: Record<string, StatusKind> = {
  PAYMENT_SHEET: "PAYMENT_SHEET",
  CONTRACT: "CONTRACT",
  ADDENDUM: "ADDENDUM",
  PRICE_LIST: "PRICE_LIST",
  CUSTOMER: "CUSTOMER",
  WORKFLOW_INSTANCE: "WORKFLOW",
};

export function auditKindLabel(kind: AuditKind): string {
  return kindLabels[kind] ?? kind;
}

export function auditKindColor(kind: AuditKind): string {
  return kindColors[kind] ?? "default";
}

export function auditActionLabel(action: string): string {
  return actionLabels[action] ?? action;
}

export function auditEntityTypeLabel(entityType: string): string {
  return entityTypeLabels[entityType] ?? entityType;
}

const ALL_ENTITY_TYPES = [
  "CUSTOMER",
  "CONTRACT",
  "ADDENDUM",
  "PRICE_LIST",
  "SERVICE_GROUP",
  "SERVICE",
  "VOLUME_PERIOD",
  "VOLUME_RECORD",
  "VOLUME_IMPORT",
  "PAYMENT_SHEET",
  "BILLING_HOLD",
  "SIGNING_SESSION",
  "WORKFLOW_INSTANCE",
  "WORKFLOW_STEP",
  "USER",
  "HTTP_REQUEST",
  "AuditExport",
  "AUDIT_QUERY",
] as const;

const DIRECTOR_ENTITY_TYPES: readonly string[] = [
  "CUSTOMER",
  "CONTRACT",
  "ADDENDUM",
  "PRICE_LIST",
  "SERVICE_GROUP",
  "SERVICE",
  "VOLUME_PERIOD",
  "VOLUME_RECORD",
  "VOLUME_IMPORT",
  "PAYMENT_SHEET",
  "BILLING_HOLD",
  "SIGNING_SESSION",
  "WORKFLOW_INSTANCE",
  "WORKFLOW_STEP",
];

const ROLE_ENTITY_TYPES: Record<string, readonly string[]> = {
  SALES_MANAGER: [
    "CUSTOMER",
    "CONTRACT",
    "ADDENDUM",
    "PRICE_LIST",
    "SERVICE_GROUP",
    "SERVICE",
    "WORKFLOW_INSTANCE",
    "WORKFLOW_STEP",
    "SIGNING_SESSION",
  ],
  LEGAL: [
    "CUSTOMER",
    "CONTRACT",
    "ADDENDUM",
    "WORKFLOW_INSTANCE",
    "WORKFLOW_STEP",
    "SIGNING_SESSION",
  ],
  OPERATIONS_LEAD: [
    "VOLUME_PERIOD",
    "VOLUME_RECORD",
    "VOLUME_IMPORT",
    "CONTRACT",
  ],
  CHIEF_ACCOUNTANT: [
    "PAYMENT_SHEET",
    "BILLING_HOLD",
    "VOLUME_PERIOD",
    "WORKFLOW_INSTANCE",
    "WORKFLOW_STEP",
    "SIGNING_SESSION",
  ],
};

export const auditEntityTypeOptions = ALL_ENTITY_TYPES.map((value) => ({
  value,
  label: auditEntityTypeLabel(value),
}));

export function auditEntityTypeOptionsForUser(
  roles: readonly string[],
  permissions: readonly string[],
) {
  if (permissions.includes("System.Admin") || roles.includes("ADMIN")) {
    return auditEntityTypeOptions;
  }
  if (permissions.includes("Audit.ReadAll") || roles.includes("DIRECTOR")) {
    return DIRECTOR_ENTITY_TYPES.map((value) => ({
      value,
      label: auditEntityTypeLabel(value),
    }));
  }
  const allowed = new Set<string>();
  for (const role of roles) {
    for (const t of ROLE_ENTITY_TYPES[role] ?? []) allowed.add(t);
  }
  if (allowed.size === 0) {
    if (permissions.includes("Customer.Read")) allowed.add("CUSTOMER");
    if (permissions.includes("Contract.Read")) {
      allowed.add("CONTRACT");
      allowed.add("ADDENDUM");
    }
    if (permissions.includes("PriceList.Read")) allowed.add("PRICE_LIST");
    if (permissions.includes("Volume.Read")) {
      allowed.add("VOLUME_PERIOD");
      allowed.add("VOLUME_RECORD");
      allowed.add("VOLUME_IMPORT");
    }
    if (permissions.includes("PaymentSheet.Read")) {
      allowed.add("PAYMENT_SHEET");
      allowed.add("BILLING_HOLD");
    }
  }
  return ALL_ENTITY_TYPES.filter((t) => allowed.has(t)).map((value) => ({
    value,
    label: auditEntityTypeLabel(value),
  }));
}

const ENTITY_ACTIONS: Record<string, readonly string[]> = {
  CUSTOMER: [
    "CUSTOMER_CREATED",
    "CUSTOMER_UPDATED",
    "CUSTOMER_SUSPENDED",
    "CUSTOMER_REACTIVATED",
    "SUSPENDED",
    "REACTIVATED",
  ],
  CONTRACT: [
    "CONTRACT_CREATED",
    "CONTRACT_UPDATED",
    "CONTRACT_METADATA_UPDATED",
    "CONTRACT_DELETED",
    "CONTRACT_CLONED",
    "CONTRACT_SUBMITTED",
    "CONTRACT_APPROVED",
    "CONTRACT_ACTIVATED",
    "CONTRACT_CANCELLED",
    "CONTRACT_EXPIRED",
  ],
  ADDENDUM: [
    "ADDENDUM_CREATED",
    "ADDENDUM_UPDATED",
    "ADDENDUM_SUBMITTED",
    "ADDENDUM_APPROVED",
    "ADDENDUM_EFFECTIVE",
    "ADDENDUM_CANCELLED",
  ],
  PRICE_LIST: [
    "PRICE_LIST_CREATED",
    "PRICE_LIST_CREATED_FROM_ADDENDUM",
    "PRICE_LIST_HEADER_UPDATED",
    "PRICE_LIST_LINES_REPLACED",
    "PRICE_LIST_VERSION_CREATED",
    "PRICE_LIST_SUBMITTED",
    "PRICE_LIST_APPROVED_FROM_ADDENDUM",
    "PRICE_LIST_EFFECTIVE",
    "PRICE_LIST_SUPERSEDED",
    "PRICE_LIST_EXPIRED",
    "PRICE_LIST_REJECTED",
    "PRICE_LIST_REVISED",
    "PRICE_LIST_CANCELLED",
    "PRICE_LIST_VALIDITY_SHORTENED",
    "PRICE_LIST_BILLING_USED",
  ],
  SERVICE_GROUP: ["SERVICE_GROUP_CREATED"],
  SERVICE: ["SERVICE_CREATED", "SERVICE_UPDATED", "SERVICE_DEACTIVATED"],
  VOLUME_PERIOD: [
    "PERIOD_CREATED",
    "PERIOD_LOCKED",
    "PERIOD_SIGNED",
    "PERIOD_REOPENED",
    "PERIOD_DELETED",
    "HOLD",
    "HOLD_ACQUIRED",
    "HOLD_RELEASED",
  ],
  VOLUME_RECORD: [
    "RECORD_REQUESTED",
    "RECORD_ACTUAL_LINKED",
    "RECORDS_BATCH_UPSERTED",
    "RECORD_UPDATED",
    "RECORD_DELETED",
    "RECORD_CONFIRMED",
    "RECORDS_CONFIRMED",
  ],
  VOLUME_IMPORT: ["IMPORT_COMMITTED", "IMPORT_DISCARDED"],
  PAYMENT_SHEET: [
    "CREATED",
    "SOURCE_CORRECTION_REQUESTED",
    "RECALCULATED",
    "RECONCILED",
    "SUBMITTED",
    "UNDER_REVIEW",
    "APPROVED",
    "REJECTED",
    "REVISION",
    "SIGNING",
    "SIGNED",
    "SIGNING_FAILED",
    "ISSUED",
    "ADJUSTMENT_CREATED",
    "ADJUSTMENT_LINE_ADDED",
  ],
  BILLING_HOLD: ["HOLD_ACQUIRED", "HOLD_RELEASED"],
  SIGNING_SESSION: [
    "SIGNING_STARTED",
    "SIGNING_COMPLETED",
    "SIGNING_RETRY_REQUIRED",
    "SIGNING_CANCELLED",
    "SIGNING_MANUAL_RETRY",
    "SIGNING_OTP_REQUESTED",
    "SIGNING_OTP_VERIFIED",
  ],
  WORKFLOW_INSTANCE: [
    "DOCUMENT_APPROVED",
    "DOCUMENT_REJECTED",
    "REVISION_REQUESTED",
    "WORKFLOW_CANCELLED",
  ],
  WORKFLOW_STEP: ["STEP_ASSIGNED", "STEP_APPROVED", "STEP_REJECTED"],
  USER: ["ENTITY_INSERT", "ENTITY_UPDATE", "ENTITY_DELETE"],
  HTTP_REQUEST: ["ATTEMPT_DENIED"],
  AuditExport: ["EXPORTED"],
  AUDIT_QUERY: ["EXPORTED"],
};

export const auditActionOptions = Object.keys(actionLabels).map((value) => ({
  value,
  label: auditActionLabel(value),
}));

export function auditActionOptionsForUser(
  roles: readonly string[],
  permissions: readonly string[],
  selectedEntityType?: string,
) {
  const allowedEntities = auditEntityTypeOptionsForUser(roles, permissions).map((o) => o.value);
  const targetEntities =
    selectedEntityType && allowedEntities.includes(selectedEntityType)
      ? [selectedEntityType]
      : allowedEntities;
  const allowedActions = new Set<string>();
  for (const entity of targetEntities) {
    for (const act of ENTITY_ACTIONS[entity] ?? []) allowedActions.add(act);
  }
  if (permissions.includes("System.Admin") || roles.includes("ADMIN")) {
    if (!selectedEntityType) return auditActionOptions;
  }
  return [...allowedActions].map((value) => ({
    value,
    label: auditActionLabel(value),
  }));
}

export function auditFieldLabel(field: string): string {
  return fieldLabels[field] ?? field;
}

export function auditStatusLabel(entityType: string, status: string | null | undefined): string {
  if (!status) return "Khởi tạo";
  const mappedKind = ENTITY_TO_STATUS_KIND[entityType];
  if (mappedKind) {
    const label = statusLabel(mappedKind, status);
    if (label !== status) return label;
  }
  return extraStatusLabels[status] ?? status;
}

export function formatAuditDiffValue(value: unknown): string {
  if (value === undefined || value === null) return "—";
  if (typeof value === "number") return value.toLocaleString("vi-VN");
  if (typeof value === "boolean") return value ? "Có" : "Không";
  if (typeof value === "string") {
    if (value === "CREDIT") return "Giảm công nợ (CREDIT)";
    if (value === "DEBIT") return "Tăng công nợ (DEBIT)";
    return extraStatusLabels[value] ?? value;
  }
  if (Array.isArray(value)) {
    return `${value.length} mục: ${JSON.stringify(value)}`;
  }
  return JSON.stringify(value);
}
