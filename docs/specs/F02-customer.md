# F02 — Quản lý Khách hàng (Customer Management)

> **Cập nhật:** 24/12/2026 · **Nền code:** `.NET 10` (`PortFlow.Customer`) + `React 19 / TypeScript` (`src/features/customers`) · **Schema DB:** `customer`
> **Nguồn yêu cầu:** Đề đồ án **QTKD_DATH** (`FR-C01` → `FR-C04`).

---

## 1. Mục tiêu và quy tắc nghiệp vụ

| Mã | Yêu cầu đề bài | Triển khai hiện tại |
|---|---|---|
| `FR-C01` | Quản lý hồ sơ khách hàng (thông tin pháp nhân, mã số thuế, địa chỉ, đại diện, liên hệ chính) | CRUD đầy đủ qua `/api/v1/customers`; tự cấp mã khách hàng (`KH000001`, ...); drawer tạo/sửa có kiểm tra hợp lệ |
| `FR-C02` | Tìm kiếm, lọc, xem chi tiết khách hàng | Tìm theo tên/mã/MST, lọc trạng thái (`ACTIVE`, `SUSPENDED`), phân trang server-side |
| `FR-C03` | Chuẩn hóa & chống trùng MST; khách tạm ngưng không tạo được hợp đồng mới | Backend tự bỏ khoảng trắng/dấu chấm ở MST (`0318 654.321` → `0318654321`), ràng buộc duy nhất + trả lỗi tiếng Việt rõ ràng; F04 chặn tạo/trình hợp đồng khi khách ở trạng thái `SUSPENDED` |
| `FR-C04` | Góc nhìn tổng quan 360° & lịch sử thay đổi | Trang chi tiết hiển thị tổng quan liên kết **Hợp đồng**, **Bảng giá**, **Bảng thanh toán** (tổng đã phát hành tự động trừ bảng điều chỉnh giảm `CREDIT`), lịch sử thay đổi bất biến (`customer.history` có trigger `customer_history_immutable`) và liên kết **Audit dùng chung** |

---

## 2. Kiến trúc & tích hợp liên phân hệ

- **Backend (`PortFlow.Customer`):**
  - `PortFlow.Customer.Api` cung cấp `ICustomerQuery` cho F04 (Contract), F05 (Pricing), F07 (Billing).
  - Tích hợp ngược các query từ F04 (`IContractCustomerQuery`), F05 (`IPricingCustomerQuery`), F07 (`IPaymentSheetQuery`) để dựng màn hình Tổng quan 360° trên chi tiết khách hàng mà vẫn tôn trọng ranh giới module.
  - Tự động ghi sự kiện vào `audit.audit_entry` qua `IAuditAppender` cho mọi thao tác tạo, sửa, tạm ngưng, kích hoạt lại.
- **Phân quyền:**
  - `Customer.Read` / `Customer.ReadAll`: xem trong phạm vi phòng ban hoặc toàn hệ thống.
  - `Customer.Create`, `Customer.Update`, `Customer.Suspend`: tạo, sửa, tạm ngưng/kích hoạt lại (chủ yếu thuộc phòng Kinh doanh).

---

## 3. Giao diện Frontend (`src/features/customers/`)

- **Routes:** `/customers` (danh sách), `/customers/:id` (chi tiết 360°).
- **Tính năng chính:**
  - `CustomerFormDrawer.tsx`: tạo/cập nhật khách hàng, hiển thị lỗi chuẩn hóa MST/trùng MST thân thiện.
  - Màn chi tiết hỗ trợ nút tắt **Tạo hợp đồng** (tự điền sẵn khách hàng), tạm ngưng/kích hoạt kèm lý do, tab **Tổng quan**, **Hợp đồng**, **Bảng giá**, **Thanh toán**, **Lịch sử thay đổi**.
  - Hiển thị cảnh báo hợp đồng sắp hết hạn (`expiringSoon`) và trạng thái tương thích nếu tài khoản không có quyền xem phân hệ liên quan.

---

## 4. Kiểm tra

```powershell
# Frontend
npm.cmd run build
npx.cmd vitest run src/features/customers

# Backend
dotnet test tests/PortFlow.Tests --filter "FullyQualifiedName~Customer"
```
