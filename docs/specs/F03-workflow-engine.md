# F03 — Động cơ Quy trình Phê duyệt (Workflow Engine & Unified Review)

> **Cập nhật:** 24/12/2026 · **Nền code:** `.NET 10` (`PortFlow.Workflow`) + `React 19 / TypeScript` (`src/features/inbox`, `src/features/review`, `src/features/workflow`, `src/features/admin/workflows`) · **Schema DB:** `workflow`
> **Nguồn yêu cầu:** Đề đồ án **QTKD_DATH** (F03 — Workflow động nhiều cấp, bỏ qua bước theo điều kiện, Yêu cầu sửa, Từ chối, Inbox thống nhất, SLA, Ủy quyền duyệt thay).

---

## 1. Mục tiêu và quy tắc nghiệp vụ

- **Quy trình duyệt cấu hình động:** Admin thiết kế quy trình nhiều cấp cho từng loại hồ sơ (`CONTRACT`, `ADDENDUM`, `PRICE_LIST`, `PAYMENT_SHEET`) qua **Workflow Designer** (`/admin/workflows`), quản lý phiên bản (`DRAFT` → `ACTIVE` → `ARCHIVED`).
- **Đánh giá điều kiện SpEL (`SpelConditionEvaluator`):** Hỗ trợ bỏ qua bước tự động theo điều kiện nghiệp vụ (ví dụ: Bảng giá v1 tự động bỏ qua bước `2. Ban Giám đốc`; chỉ khi v2 giảm giá > 10% so với v1 thì bước Ban Giám đốc mới tự động kích hoạt).
- **4 hành động phê duyệt chuẩn:**
  1. `APPROVE` (Duyệt / **Duyệt & Ký**): chuyển sang bước tiếp theo hoặc kết thúc `APPROVED` (nếu là bước cuối).
  2. `REQUEST_REVISION` (Yêu cầu chỉnh sửa — bắt buộc nhập lý do): trả hồ sơ về người lập; khi người lập gửi lại, hệ thống tăng **Vòng duyệt (`round`)** và giữ nguyên toàn bộ lịch sử các vòng trước (`NFR-04`).
  3. `REJECT` (Từ chối — bắt buộc nhập lý do): hỗ trợ 2 chính sách cấu hình theo bước (`TERMINATE` — kết thúc hẳn hồ sơ, hoặc `BACK_TO_SUBMITTER` — trả về người lập).
  4. **Ủy quyền duyệt thay (`onBehalfOf`):** Người được ủy quyền hợp lệ thấy hồ sơ trong Inbox và duyệt thay với đầy đủ vết người thực hiện + người ủy quyền.
- **Tách quyền & kiểm soát thực thi:**
  - `StepActorFilter` kiểm tra đúng người được giao (`assignee_user_ids`), không cho người trình tự duyệt bước của mình và chặn `ADMIN` (SoD); từ chối trả `403` đồng thời ghi audit `ActionDenied` ở transaction riêng.
  - **Ràng buộc OTP ở Bước 1 Bảng thanh toán:** `WorkflowInstanceController.Approve` kiểm tra header `X-Signing-Otp-Challenge` khi `DocumentType == "PAYMENT_SHEET"` và `Step.Order == 1` (Kế toán trưởng ký OTP chịu trách nhiệm số liệu, in khung tích xanh trên PDF).

---

## 2. Quy trình duyệt chuẩn đang áp dụng (Seed mặc định)

| Loại hồ sơ | Chuỗi bước duyệt | Hành vi ký điện tử & điều kiện |
|---|---|---|
| `CONTRACT` | `1. Rà soát Kinh doanh` (`SALES_MANAGER`) → `2. Pháp chế` (`LEGAL`) → `3. Ban Giám đốc` (`DIRECTOR`) | Bước 3 hiển thị nút **`Duyệt & Ký`** (OTP + đóng mộc tròn đỏ) |
| `ADDENDUM` | `1. Rà soát Kinh doanh` (`SALES_MANAGER`) → `2. Pháp chế` (`LEGAL`) → `3. Ban Giám đốc` (`DIRECTOR`) | Tuân theo cờ `requiresESign` của loại hồ sơ (§4.10); khi bật, bước 3 hiển thị **`Duyệt & Ký`** |
| `PRICE_LIST` | `1. Trưởng phòng Kinh doanh` (`SALES_MANAGER`) → `2. Ban Giám đốc` (`DIRECTOR`, có điều kiện) | Tự động bỏ qua bước 2 với v1 hoặc giảm ≤ 10%; bật bước 2 khi tạo phiên bản mới giảm > 10% |
| `PAYMENT_SHEET` | `1. Kế toán trưởng` (`CHIEF_ACCOUNTANT`) → `2. Ban Giám đốc` (`DIRECTOR`) | Bước 1 **`Duyệt & Ký`** (OTP tích xanh nội bộ) → Bước 2 **`Duyệt & Ký`** (OTP + mộc tròn đỏ công ty) |

---

## 3. Giao diện Inbox & Màn hình Duyệt hợp nhất (`/review/:documentType/:documentId`)

- **Inbox (`/`):** 3 tab (`Chờ tôi duyệt`, `Tôi đã gửi`, `Đã xử lý`), lọc loại hồ sơ, đếm SLA quá hạn, hỗ trợ duyệt nối tiếp (`Mở hồ sơ tiếp theo`).
- **Bố cục 3 hàng đồng bộ (`ReviewPage.tsx`):**
  - **Thanh tác vụ dính (`MyTaskCard`):** hiển thị nút hành động phù hợp theo bước (`Duyệt` / `Duyệt & Ký`, `Yêu cầu sửa`, `Từ chối`). Khi đã duyệt xong không hiển thị banner cố định gây lệch cột mà thông báo nổi `1,5s` (toast).
  - **Hàng 1:** `DocumentSummaryCard` (tóm tắt hồ sơ 2 tầng, hiển thị tên khách hàng cho cả Bảng giá) | `WorkflowProgressCard` (tiến độ duyệt đồng chiều cao).
  - **Hàng 2:** `ReviewDocumentPreview` (nhúng PDF trực tiếp + `Ghi chú theo điều khoản` cho HĐ/Phụ lục, hoặc PDF + bảng chi tiết cho Bảng thanh toán, hoặc bảng giá) | `SigningStatusSideCard` (khung `Chi tiết phiên ký` cố định, tự cập nhật mỗi `2s` và tự tải lại PDF đã ký ngay khi `SIGNED`).
  - **Hàng 3:** `Lịch sử duyệt` tràn ngang 100% + lịch sử các vòng duyệt trước (`PreviousSubmissions`).
- **Tiện ích thao tác nhanh:**
  - Nút **`Sửa hồ sơ`** trên hồ sơ Hợp đồng bị yêu cầu sửa điều hướng thẳng vào `/contracts/:id/edit`.
  - Sau mọi thao tác duyệt / trả sửa / từ chối trong `ApprovalActionModal`, frontend tự động gọi `markDocumentNotificationsRead(documentId)` để đánh dấu đã đọc các thông báo liên quan trên Chuông.

---

## 4. API chính (`/api/v1`)

- `GET /inbox`, `GET /workflow-instances/{id}`, `GET /workflow-instances/by-document?documentType=...&documentId=...`
- `POST /workflow-instances/{id}/steps/{stepId}/approve` (nhận `Idempotency-Key` và `X-Signing-Otp-Challenge` khi bước yêu cầu OTP)
- `POST /workflow-instances/{id}/steps/{stepId}/request-revision`
- `POST /workflow-instances/{id}/steps/{stepId}/reject`
- `GET/POST/PUT /admin/workflow-definitions`, `POST .../activate`, `POST .../archive`
