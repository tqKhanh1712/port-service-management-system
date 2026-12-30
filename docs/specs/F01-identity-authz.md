# F01 — Định danh, Phân quyền (RBAC), Tách quyền (SoD) & Ủy quyền

> **Cập nhật:** 24/12/2026 · **Nền code:** `.NET 10` (`PortFlow.Identity`) + `React 19 / TypeScript` (`src/features/auth`, `src/features/delegation`, `src/features/admin`) · **Schema DB:** `identity`
> **Nguồn yêu cầu:** Đề đồ án **QTKD_DATH** (F01 — Xác thực SSO, RBAC theo vai trò/phòng ban, Tách quyền SoD, Ủy quyền duyệt thay, Cấu hình loại hồ sơ §4.10).

---

## 1. Mục tiêu và kiến trúc xác thực

- **Đăng nhập tập trung (SSO):** Sử dụng **Keycloak** (realm `portflow`, chuẩn OIDC **Authorization Code + PKCE S256**, public SPA client `portflow-web`).
- **Xác thực phía API:** `PortFlow.Identity` xác thực JWT bằng JWKS (`iss`, `aud = portflow-api`), hỗ trợ JIT sync người dùng vào bảng `identity.app_user` kết hợp job đồng bộ định kỳ từ Keycloak Admin API (`KeycloakUserSyncJob`).
- **Phạm vi phòng ban (`department` claim):** Token mang claim phòng ban; mọi truy vấn và thao tác đều kiểm tra kép gồm **Quyền chức năng (`[RequirePermission]`)** và **Phạm vi dữ liệu (`[RequireScope]`)**.
- **Đăng xuất sạch:** Frontend đăng xuất trực tiếp qua OIDC mà không hiển thị cảnh báo phiên hết hạn giả khi người dùng chủ động đăng xuất.

---

## 2. Danh sách 9 vai trò hệ thống & 10 tài khoản mẫu

Hệ thống thiết kế **9 vai trò cốt lõi** (có khóa bảo vệ trên màn hình Quản trị › Vai trò & quyền):

| Mã vai trò | Tên hiển thị | Tài khoản mẫu (`Portflow@123`) | SĐT OTP mẫu | Vai trò nghiệp vụ |
|---|---|---|---|---|
| `ADMIN` | Quản trị hệ thống | `admin` (Quản Trị) | `0901000009` | Cấu hình người dùng, phòng ban, vai trò, loại hồ sơ, workflow, job định kỳ, xử lý phiên ký & kiểm tra toàn vẹn Audit. **Không có quyền phê duyệt nghiệp vụ (SoD).** |
| `DIRECTOR` | Ban Giám đốc | `director` (Võ Thị Giang)<br>`director2` (Đỗ Văn Hải) | `0901000001`<br>`0901000010` | Phê duyệt bước cuối & ký điện tử đóng mộc tròn đỏ công ty; tạo/nhận ủy quyền duyệt thay; xem Audit toàn công ty (ẩn log kỹ thuật IT). |
| `SALES` | Nhân viên Kinh doanh | `sales01` (Nguyễn Văn An) | `0901000003` | Lập/sửa Khách hàng, Hợp đồng, Phụ lục, Bảng giá; trình duyệt; sửa hồ sơ khi bị yêu cầu chỉnh sửa. |
| `SALES_MANAGER` | Trưởng phòng Kinh doanh | `salesmgr` (Trần Thị Bình) | `0901000002` | Duyệt bước 1 (Hợp đồng, Phụ lục, Bảng giá); xem Audit trong phạm vi phòng Kinh doanh. |
| `LEGAL` | Pháp chế | `legal01` (Hoàng Văn Em) | `0901000008` | Thẩm định pháp lý bước 2 (Hợp đồng, Phụ lục), ghi chú trực tiếp theo điều khoản trên PDF, yêu cầu chỉnh sửa hoặc duyệt chuyển Ban Giám đốc; xem Audit phạm vi pháp lý. |
| `OPERATIONS` | Nhân viên Khai thác | `ops01` (Lê Văn Cường) | `0901000005` | Xem Hợp đồng khai thác (**ẩn giá trị hợp đồng**), mở kỳ sản lượng, nhập sản lượng 2 bước & import CSV. Không được khóa/mở lại kỳ. |
| `OPERATIONS_LEAD` | Trưởng phòng Khai thác | `opslead` (Trần Đình Trọng) | `0901000004` | Đối soát sản lượng, **Khóa & Ký xác nhận** kỳ (OTP tích xanh nội bộ), Mở lại kỳ có lý do (≥ 10 ký tự); xem Audit phạm vi Khai thác. |
| `ACCOUNTANT` | Kế toán | `acc01` (Phạm Thị Dung) | `0901000006` | Lập bảng thanh toán, ghi nhận sai lệch, tính lại, đối soát, trình duyệt, phát hành, lập bảng điều chỉnh CREDIT/DEBIT. |
| `CHIEF_ACCOUNTANT` | Kế toán trưởng | `chiefacc` (Bùi Văn Khoa) | `0901000007` | Duyệt & Ký bước 1 Bảng thanh toán (**xác thực OTP tích xanh nội bộ**); theo dõi xử lý phiên ký; xem Audit phạm vi Kế toán. |

> **Ghi chú thiết kế tổ chức:** Ba phòng lập hồ sơ/nhập liệu (`Kinh doanh`, `Khai thác`, `Kế toán`) tách **2 cấp kiểm soát chéo (Maker – Checker)** giữa Nhân viên và Trưởng phòng. Riêng **Pháp chế (`LEGAL`)** không khởi tạo hồ sơ nghiệp vụ mà chỉ thực hiện thẩm định pháp lý chuyên môn ở bước 2, nên chỉ cần 1 vai trò độc lập để tránh phình quy trình duyệt.

---

## 3. Quy tắc bảo mật & kiểm soát nội bộ

1. **Tách quyền SoD (Separation of Duties):**
   - `ADMIN` bị chặn ở cả tầng cấu hình quyền lẫn backend (`AUTH_SOD_VIOLATION`) nếu cố thực hiện hành động phê duyệt (`Workflow.Act`).
   - Người trình duyệt hồ sơ không thể tự duyệt bước do chính mình gửi (kiểm tra trong F03).
2. **Ẩn dữ liệu nhạy cảm theo vai trò:**
   - Phòng Khai thác (`OPERATIONS`, `OPERATIONS_LEAD`) tra cứu hợp đồng phục vụ ghi nhận sản lượng qua màn hình **Hợp đồng khai thác** nhưng không hiển thị giá trị tài chính hợp đồng.
3. **Ủy quyền duyệt thay (Delegation — `/delegations`):**
   - Người phê duyệt (ví dụ `director`) có thể ủy quyền tạm thời cho người nhận (`director2`) trong khoảng thời gian xác định, theo toàn bộ hoặc theo từng loại hồ sơ cụ thể, có lý do bắt buộc.
   - Mọi hành động duyệt thay được ghi nhận rõ `actor` và `onBehalfOf` trong lịch sử duyệt & Audit.
4. **Cấu hình Loại hồ sơ (§4.10 — `/admin/document-types`):**
   - Hỗ trợ bật/tắt cờ **`Cần ký số` (`requiresESign`)** độc lập cho từng loại hồ sơ (`CONTRACT`, `ADDENDUM`, `PAYMENT_SHEET`, `PRICE_LIST`).
   - Khi trình duyệt, hệ thống chụp lại cấu hình `requiresESign` vào hồ sơ để không bị ảnh hưởng nếu quản trị đổi cấu hình giữa chừng.

---

## 4. API & Màn hình Frontend

- **API chính (`/api/v1`):** `/me`, `/users`, `/users/lookup`, `/users/sync`, `/departments`, `/roles`, `/document-types`, `/delegations`.
- **Frontend (`portflow-web`):**
  - `/login`, `/auth/callback`, `/account`, `/forbidden`
  - `/delegations`
  - `/admin/users`, `/admin/departments`, `/admin/roles`, `/admin/document-types`, `/admin/outbox`
