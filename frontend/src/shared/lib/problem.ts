import axios from "axios";

export interface Problem {
  type?: string;
  title?: string;
  status?: number;
  detail?: string;
  errorCode?: string;
  correlationId?: string;
  errors?: ProblemFieldError[];

  [extra: string]: unknown;
}

export interface ProblemFieldError {
  field?: string;
  code?: string;
  message?: string;
}

const MESSAGES: Record<string, string> = {
  AUTH_UNAUTHENTICATED: "Phiên đăng nhập đã hết hạn, vui lòng đăng nhập lại.",
  AUTH_TOKEN_EXPIRED: "Phiên đăng nhập đã hết hạn, vui lòng đăng nhập lại.",
  AUTH_INVALID_TOKEN: "Phiên đăng nhập không hợp lệ, vui lòng đăng nhập lại.",
  AUTH_USER_INACTIVE: "Tài khoản đã bị vô hiệu hóa.",
  AUTH_USER_NOT_PROVISIONED: "Tài khoản chưa được gán phòng ban.",
  AUTH_FORBIDDEN: "Bạn không có quyền thực hiện thao tác này.",
  AUTH_SOD_VIOLATION: "Tài khoản quản trị không được tham gia duyệt (tách quyền).",
  AUTH_IDP_UNAVAILABLE: "Máy chủ đăng nhập (Keycloak) không phản hồi.",
  AUTH_DELEGATION_OVERLAP:
    "Khoảng thời gian trùng với một ủy quyền đang hiệu lực. Thu hồi ủy quyền đó hoặc chọn ngày khác.",
  AUTH_SYSTEM_ROLE_IMMUTABLE: "Vai trò hệ thống không sửa được.",
  AUTH_DEPARTMENT_CODE_EXISTS: "Mã phòng ban đã tồn tại.",

  SYS_BAD_REQUEST: "Yêu cầu không hợp lệ.",
  SYS_NOT_FOUND: "Không tìm thấy dữ liệu.",
  SYS_IDEMPOTENCY_KEY_REQUIRED: "Thiếu khóa chống gửi trùng (Idempotency-Key).",
  SYS_IDEMPOTENCY_KEY_REUSED: "Yêu cầu này đã được gửi với nội dung khác. Hãy thao tác lại.",
  SYS_IDEMPOTENCY_IN_PROGRESS: "Yêu cầu trước vẫn đang được xử lý, vui lòng đợi.",
  SYS_FILE_TOO_LARGE: "Tệp vượt quá 25 MB.",
  SYS_FILE_TYPE_NOT_ALLOWED: "Chỉ nhận tệp PDF, DOCX, XLSX, PNG, JPG.",
  SYS_ATTACHMENT_ENTITY_UNSUPPORTED: "Loại hồ sơ này không hỗ trợ tệp đính kèm.",
  SYS_DATA_INTEGRITY: "Dữ liệu vi phạm ràng buộc, vui lòng kiểm tra lại.",
  SYS_INTERNAL: "Lỗi hệ thống. Vui lòng thử lại hoặc gửi mã tra cứu cho IT.",

  WF_NOT_ASSIGNEE: "Bạn không phải người duyệt của bước này.",
  WF_STEP_NOT_ACTIVE: "Bước này vừa được người khác xử lý.",
  WF_CONFLICT: "Bước này vừa được người khác xử lý.",
  WF_ALREADY_VOTED: "Bạn đã gửi ý kiến cho bước này rồi.",
  WF_COMMENT_REQUIRED: "Vui lòng nhập ý kiến khi từ chối hoặc yêu cầu sửa.",
  WF_CONDITION_ERROR: "Điều kiện duyệt được cấu hình sai. Vui lòng liên hệ quản trị viên.",
  WF_NO_ACTIVE_DEFINITION: "Loại hồ sơ này chưa có quy trình duyệt đang áp dụng.",
  WF_DEFINITION_INVALID: "Định nghĩa quy trình chưa hợp lệ.",
  WF_DEFINITION_NOT_EDITABLE: "Chỉ sửa được định nghĩa ở trạng thái nháp.",
  WF_DEFINITION_NOT_FOUND: "Không tìm thấy định nghĩa quy trình.",
  WF_UNKNOWN_DOCUMENT_TYPE: "Loại hồ sơ này chưa được module nào hỗ trợ duyệt.",
  WF_ALREADY_RUNNING: "Hồ sơ đang trong một luồng duyệt khác.",
  WF_NO_ASSIGNEE: "Không tìm được người duyệt cho một bước (người gửi không được tự duyệt).",
  WF_NOT_SUBMITTER: "Chỉ người gửi hồ sơ mới thực hiện được thao tác này.",
  WF_INVALID_STATE: "Luồng duyệt không còn ở trạng thái cho phép thao tác này.",
  WF_INSTANCE_NOT_FOUND: "Không tìm thấy luồng duyệt.",
  WF_STEP_NOT_FOUND: "Không tìm thấy bước duyệt.",

  CUS_TAX_CODE_DUPLICATE: "Mã số thuế đã tồn tại trong hệ thống.",
  CUS_TAX_CODE_INVALID: "Mã số thuế phải gồm 10 hoặc 13 chữ số (vd: 0101234567-001).",
  CUS_NOT_FOUND: "Không tìm thấy khách hàng hoặc bạn không có quyền xem.",
  CUS_VERSION_CONFLICT: "Hồ sơ khách hàng vừa được người khác cập nhật.",

  CTR_NOT_FOUND: "Không tìm thấy hợp đồng hoặc bạn không có quyền xem.",
  CTR_NOT_EDITABLE: "Chỉ được sửa hợp đồng khi đang ở trạng thái Nháp hoặc Yêu cầu sửa.",
  CTR_CUSTOMER_NOT_ACTIVE:
    "Khách hàng đang tạm ngưng – không thể tạo hoặc gửi duyệt hợp đồng mới.",
  CTR_ATTACHMENT_REQUIRED: "Hồ sơ chưa đáp ứng yêu cầu nội dung hoặc tệp đính kèm theo cấu hình.",
  CTR_UNKNOWN_SERVICE: "Có mã dịch vụ không còn hoạt động trong danh mục.",
  CTR_ALREADY_IN_WORKFLOW: "Hợp đồng đang nằm trong một luồng phê duyệt khác.",
  CTR_CANCEL_REASON_REQUIRED:
    "Hủy hợp đồng đã duyệt hoặc đang hiệu lực cần lý do ít nhất 10 ký tự sau khi bỏ khoảng trắng đầu/cuối.",
  CTR_CRITICAL_FIELD_READONLY: "Các điều khoản trọng yếu chỉ được thay đổi thông qua phụ lục.",
  CTR_VERSION_CONFLICT: "Hợp đồng vừa được người khác cập nhật.",
  ADD_NOT_FOUND: "Không tìm thấy phụ lục hoặc bạn không có quyền xem.",
  ADD_EXTENSION_WINDOW:
    "Chỉ được gia hạn khi hợp đồng còn tối đa 90 ngày hiệu lực hoặc hết hạn trong vòng 30 ngày.",
  ADD_EXTENSION_PENDING: "Hợp đồng đang có một phụ lục gia hạn chờ xử lý.",
  ADD_EFFECTIVE_OUT_OF_CONTRACT:
    "Ngày hiệu lực của phụ lục nằm ngoài khoảng thời gian hiệu lực của hợp đồng.",

  PRC_NOT_FOUND: "Không tìm thấy bảng giá hoặc bạn không có quyền xem.",
  PRC_OVERLAP:
    "Khoảng thời gian hiệu lực bị trùng với bảng giá khác. Vui lòng đổi ngày hoặc tạo phiên bản mới từ bảng giá hiện hành.",
  PRC_RETROACTIVE_BILLED:
    "Kỳ này đã lập bảng thanh toán – không thể thay đổi đơn giá hồi tố.",
  PRC_VERSION_CONFLICT: "Đang có phiên bản mới hơn ở trạng thái nháp hoặc chờ duyệt.",
  PRC_VERSION_NOT_LATEST: "Chỉ được tạo phiên bản mới từ phiên bản đã duyệt mới nhất.",
  PRC_USED_IN_BILLING:
    "Bảng giá này đã được sử dụng để lập bảng thanh toán – không thể chỉnh sửa.",

  // Module Volume (F06) - Thông báo lỗi nghiệp vụ Khai thác & Sản lượng
  VOL_PERIOD_NOT_FOUND: "Không tìm thấy kỳ sản lượng yêu cầu.",
  VOL_RECORD_NOT_FOUND: "Không tìm thấy bản ghi sản lượng.",
  VOL_CONTRACT_NOT_BILLABLE: "Hợp đồng chưa sẵn sàng hoặc không ở trạng thái hiệu lực (ACTIVE).",
  VOL_PERIOD_OUTSIDE_CONTRACT: "Khoảng thời gian kỳ sản lượng nằm ngoài thời hạn hiệu lực của hợp đồng.",
  VOL_PERIOD_OVERLAP: "Khoảng thời gian này đã có kỳ sản lượng cho hợp đồng được chọn (trùng lặp kỳ). Vui lòng chọn khoảng thời gian khác.",
  VOL_PERIOD_LOCKED: "Kỳ sản lượng này đã bị khóa chốt số liệu. Không thể thêm, sửa hoặc xóa bản ghi.",
  VOL_INVALID_TRANSITION: "Trạng thái kỳ sản lượng không cho phép thực hiện thao tác này.",
  VOL_PENDING_RECORDS: "Còn các bản ghi sản lượng đang chờ đối soát (Pending). Vui lòng xác nhận đối soát toàn bộ trước khi khóa kỳ.",
  VOL_PERIOD_HELD_BY_BILLING: "Kỳ sản lượng này đang được phòng Tính cước (Billing) sử dụng lập bảng thanh toán. Không thể mở lại.",
  VOL_PERIOD_NOT_LOCKED: "Kỳ sản lượng hiện chưa khóa.",
  VOL_PERIOD_CHANGED_SINCE_CALC: "Kỳ sản lượng đã có thay đổi số liệu sau khi tính cước.",
  VOL_REOPEN_REASON_REQUIRED: "Mở lại kỳ sản lượng yêu cầu phải nhập lý do cụ thể (tối thiểu 10 ký tự).",
  VOL_RECORD_INVALID: "Thông tin bản ghi sản lượng không hợp lệ. Vui lòng kiểm tra lại dịch vụ, số lượng và ngày phát sinh.",
  VOL_UNKNOWN_SERVICE: "Mã dịch vụ không tồn tại trong danh mục dịch vụ cảng hoặc đang bị vô hiệu hóa.",
  VOL_UOM_MISMATCH: "Đơn vị tính không khớp với đơn vị chuẩn của dịch vụ trong danh mục.",
  VOL_DATE_OUT_OF_PERIOD: "Ngày phát sinh của bản ghi nằm ngoài khoảng thời gian của kỳ sản lượng.",
  VOL_DUPLICATE_REFERENCE: "Trùng lặp số tham chiếu/số phiếu (EIR, chứng từ) trong cùng đợt ghi nhận.",
  VOL_BATCH_TOO_LARGE: "Số lượng bản ghi trong một lần cập nhật vượt quá giới hạn 2.000 dòng.",
  VOL_RECORD_VERSION_CONFLICT: "Bản ghi này vừa được người khác cập nhật. Vui lòng tải lại trang.",
  VOL_PERIOD_DELETE_NOT_ALLOWED: "Chỉ được xóa kỳ sản lượng đang mở và chưa có bất kỳ dữ liệu sản lượng nào.",
  VOL_PERIOD_NOT_EMPTY: "Kỳ sản lượng đã có bản ghi phát sinh, không thể xóa.",
  VOL_IMPORT_DUPLICATE_FILE: "Tệp dữ liệu này đã được tải lên cho kỳ sản lượng trước đó.",
  VOL_IMPORT_NOT_VALIDATED: "Chỉ tệp dữ liệu đã kiểm tra hợp lệ 100% mới được áp dụng vào hệ thống.",
  VOL_IMPORT_NOT_FOUND: "Không tìm thấy phiên tải lên dữ liệu.",
  VOL_IMPORT_ALREADY_COMMITTED: "Đợt nhập dữ liệu đã được ghi nhận vào hệ thống thành công.",
  VOL_FILE_TOO_LARGE: "Tệp tải lên vượt quá dung lượng tối đa cho phép (10 MB).",
  VOL_FILE_TYPE_NOT_ALLOWED: "Định dạng tệp không được hỗ trợ. Vui lòng chọn tệp Excel (.xlsx) hoặc CSV.",

  SYS_CONCURRENT_MODIFICATION: "Dữ liệu vừa được người khác cập nhật. Vui lòng tải lại.",
  SYS_VALIDATION: "Dữ liệu chưa hợp lệ.",
  SYS_FORBIDDEN: "Bạn không có quyền thực hiện thao tác này.",
};

export const CONFLICT_CODES = new Set([
  "WF_CONFLICT",
  "WF_STEP_NOT_ACTIVE",
  "CTR_VERSION_CONFLICT",
  "CUS_VERSION_CONFLICT",
  "SYS_CONCURRENT_MODIFICATION",
]);

export function isConflict(error: unknown): boolean {
  const code = errorCodeOf(error);
  return code !== undefined && CONFLICT_CODES.has(code);
}

export function fieldErrorsOf(error: unknown): ProblemFieldError[] {
  return problemOf(error)?.errors ?? [];
}

export function problemOf(error: unknown): Problem | undefined {
  if (!axios.isAxiosError(error)) return undefined;
  const data: unknown = error.response?.data;
  return data && typeof data === "object" ? (data as Problem) : undefined;
}

export function errorCodeOf(error: unknown): string | undefined {
  return problemOf(error)?.errorCode;
}

export function statusOf(error: unknown): number | undefined {
  return axios.isAxiosError(error) ? error.response?.status : undefined;
}

export function errorMessage(error: unknown): string {
  const problem = problemOf(error);
  const f04Detail = /^(CTR_|ADD_)/.test(problem?.errorCode ?? "") ? problem?.detail : undefined;
  const text =
    f04Detail ||
    (problem?.errorCode && MESSAGES[problem.errorCode]) ||
    problem?.detail ||
    (axios.isAxiosError(error) && !error.response
      ? "Không kết nối được máy chủ PortFlow."
      : "Đã xảy ra lỗi.");
  return problem?.correlationId ? `${text} (Mã tra cứu: ${problem.correlationId})` : text;
}
