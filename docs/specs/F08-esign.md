# F08 — Ký điện tử (E-Sign), Xác thực SMS OTP & Simulator

> **Cập nhật:** 24/12/2026 · **Nền code:** `.NET 10` (`PortFlow.ESign`, `PortFlow.ESign.Simulator`) + `React 19 / TypeScript` (`src/features/esign`) · **Schema DB:** `esign`
> **Nguồn yêu cầu:** Đề đồ án **QTKD_DATH** (F08 — Ký điện tử tách rời trạng thái duyệt `QĐ-01`, cấu hình bật/tắt theo loại hồ sơ §4.10, `PAY-06`, `PAY-07`, quản lý phiên ký & toàn vẹn SHA-256).

---

## 1. Kiến trúc & Nguyên tắc cốt lõi

1. **Tách riêng trạng thái ký khỏi trạng thái duyệt (`QĐ-01`):**
   - Phê duyệt kết thúc ở `APPROVED`; ký điện tử chạy vòng đời độc lập:
     `PENDING_SEND` → `SENDING` → `IN_PROGRESS` → `SIGNED` (hoặc `FAILED` / `CANCELLED` / `EXPIRED` / `PENDING_MANUAL_RETRY`).
   - Nếu ký lỗi/hủy/hết hạn, **hồ sơ vẫn giữ `APPROVED`** để gửi ký lại mà không phải duyệt lại từ đầu (`PAY-07`).
2. **Loại hồ sơ hỗ trợ ký điện tử (`Portflow:ESign:DocumentTypes`):**
   - Hỗ trợ đầy đủ 3 loại hồ sơ pháp nhân: **`CONTRACT`**, **`ADDENDUM`**, **`PAYMENT_SHEET`** (phụ thuộc thêm cờ `requiresESign` cấu hình tại Quản trị › Loại hồ sơ theo §4.10).
   - Ngoài ra, cơ chế **SMS OTP nội bộ** dùng chung cho:
     - **Trưởng phòng Khai thác** khi `Khóa & Ký xác nhận` kỳ sản lượng (`VOLUME_PERIOD`).
     - **Kế toán trưởng** khi duyệt bước 1 Bảng thanh toán (`PAYMENT_SHEET`).
3. **Phân cấp 2 loại dấu ký trực quan trên PDF (`PdfDocuments.cs`):**
   - **Cấp Trưởng phòng (`TP Khai thác`, `Kế toán trưởng`):** Ký xác thực OTP nội bộ chịu trách nhiệm số liệu → **Khung chữ ký tích xanh (`#15803D`), KHÔNG đóng mộc tròn đỏ**.
   - **Cấp Ban Giám đốc (`DIRECTOR`):** Ký đại diện pháp nhân qua phiên E-Sign → **Khung chữ ký điện tử kèm Mộc tròn đỏ công ty (`#C62828`)** được đóng tự động bởi Simulator tại tọa độ `SIG_POS` nhúng trong metadata PDF.
4. **Trải nghiệm 1 chạm `Duyệt & Ký` (`RequireOtp = true`):**
   - Khi `Portflow:ESign:RequireOtp=true`, `ApprovedSigningListener` **không tự gửi ký ngầm** trước khi có OTP.
   - Trên màn hình Duyệt (`/review/...`), Ban Giám đốc bấm 1 nút **`Duyệt & Ký`** → mở `OtpSigningModal` (nhận & xác thực mã OTP 6 số) → backend lần lượt chốt duyệt Workflow và khởi tạo phiên ký E-Sign kèm header `X-Signing-Otp-Challenge`.
   - `SigningService` tự động sắp xếp người ký hiện tại lên vị trí ưu tiên (`Order = 1`) khi tạo danh sách `signing_signer`.

---

## 2. Xác thực SMS OTP & Hộp thư giả lập (`/sms-inbox`)

- **Migration:** `V2026_12_21_0900__signing_otp_sms.sql` (tạo bảng `esign.signing_otp_challenge` và `esign.sms_simulator_message`).
- **Cổng gửi SMS (`ISmsSender`):** Môi trường dev/demo sử dụng `SimulatorSmsSender` ghi trực tiếp tin nhắn OTP 6 số vào DB (sẵn sàng thay bằng Viettel/VNPT/eSMS khi lên production).
- **API OTP (`SigningOtpController` — `/api/v1/signing-otp`):**
  - `POST /api/v1/signing-otp/request`: sinh mã OTP 6 số cho `(DocumentType, DocumentId)` gửi tới SĐT đăng ký của tài khoản đang đăng nhập.
  - `POST /api/v1/signing-otp/verify`: kiểm tra mã OTP, đánh dấu challenge đã xác thực để truyền qua header `X-Signing-Otp-Challenge`.
  - `GET /api/v1/signing-otp/simulator-inbox` (`AllowAnonymous`, chỉ mở khi `Provider == "simulator"`): phục vụ trang **`/sms-inbox`** trên Frontend để mở song song ở Tab 2 nhận OTP mà không bị đăng xuất khi chuyển tài khoản demo ở Tab 1.

---

## 3. API Phiên ký & Hàng đợi xử lý lỗi (`/api/v1`)

- `GET /signing-sessions?documentType=...&documentId=...`: danh sách phiên ký theo quyền đọc hồ sơ.
- `GET /signing-sessions/{id}`: chi tiết phiên, danh sách người ký, dòng thời gian (`timeline`) đến từng giây & mã băm SHA-256.
- `GET /signing-sessions/{id}/files/{kind}` (`original` / `signed`): lấy presigned URL MinIO (300s).
- `GET /signing-sessions/{id}/files/{kind}/content`: stream trực tiếp PDF kèm header `X-Document-Sha256`, `X-Document-Draft=false`, `X-Document-Signed`.
- `POST /signing-sessions/{id}/cancel` (`ESign.Cancel`, `Idempotency-Key`): hủy phiên đang chạy kèm lý do.
- `POST /signing-sessions/{id}/retry` (`ESign.Admin`, `Idempotency-Key`): thử gửi lại thủ công các phiên ở `PENDING_MANUAL_RETRY`.
- `GET /admin/signing-sessions` (`ESign.Admin`): hàng đợi các phiên ký gặp lỗi cần xử lý (hiện cấp quyền cho `ADMIN`, `CHIEF_ACCOUNTANT`, `ACCOUNTANT`).
- `POST /webhooks/esign` (`AllowAnonymous`, rate-limited, tối đa 64 KiB): nhận callback HMAC-SHA256 từ E-Sign Simulator, ghi bền vững qua `esign.webhook_inbox` chống trùng.

---

## 4. Giao diện Frontend (`src/features/esign/`)

- **`/esign` (`ESignPage`):** Quản lý tập trung phiên ký theo loại hồ sơ & khách hàng (Hợp đồng, Phụ lục, Bảng thanh toán), xem dòng thời gian, tải PDF gốc/đã ký, gửi ký lại hoặc hủy phiên.
- **`/admin/signing-sessions` (`ESignAdminPage`):** Hàng đợi `Phiên ký cần xử lý` cho các phiên đã hết số lần gửi tự động.
- **`/sms-inbox` (`SmsInboxPage`):** Hộp thư SMS OTP giả lập công khai (môi trường dev/demo), tự làm mới định kỳ, hỗ trợ lọc theo SĐT & sao chép nhanh mã 6 số.
- **`SigningStatusSideCard.tsx`:** Thẻ `Chi tiết phiên ký` nhúng cố định ở cột phải màn hình Duyệt (`/review/...`) và Chi tiết Phụ lục (`/addenda/:id`); tự poll mỗi `2s` trong lúc ký (`Chờ gửi ký → Đang gửi → Đang ký → Đã ký`) và tự động invalidate cache để khung PDF bên trái hiển thị ngay bản đã đóng mộc đỏ khi `SIGNED`.
- **`OtpSigningModal.tsx`:** Hộp thoại gửi & nhập mã OTP 6 số dùng chung cho Hợp đồng, Phụ lục, Bảng thanh toán và Khóa kỳ sản lượng.

---

## 5. Quy tắc vận hành, SPI tích hợp & Kiểm tra

- **SPI tích hợp Backend (`PortFlow.ESign.Api`):** Module sở hữu hồ sơ đăng ký `ISignableDocumentHandler` (`LoadForSigningAsync`, `CheckReadAsync`, `CheckSendAsync`, `OnSigningStartedAsync`, `OnSignedAsync`, `OnSigningFailedAsync`) và `IDocumentRenderer` trả `RenderedDocument(FileName, ContentType, Content, Draft)` kèm `Sha256`.
- **Chống trùng & Backoff:** Mỗi hồ sơ chỉ có 1 phiên ký hoạt động (`PENDING_SEND` / `SENDING` / `IN_PROGRESS`), hồ sơ đã `SIGNED` không ký lại. Lỗi gửi tự retry backoff `10s → 20s → 40s…` (tối đa 10 phút); quá 5 lần lỗi chuyển `PENDING_MANUAL_RETRY` chờ xử lý thủ công (`ESign.Admin`).
- **Bảo mật Webhook & Đối soát dự phòng:** Webhook giới hạn `64 KiB`, xác thực HMAC-SHA256 lệch tối đa `300s`, lưu `esign.webhook_inbox` chống trùng; worker poll dự phòng mỗi `15 phút` cho phiên quá `1 giờ` chưa cập nhật, TTL phiên `7 ngày`, tự phục hồi claim `SENDING` sau `2 phút`; PDF gốc/đã ký lưu riêng trên MinIO, kiểm SHA-256, giới hạn `25 MiB`.

```powershell
# Chạy E-Sign Simulator (cổng 8090, mặc định độ trễ ký 10 giây)
dotnet run --project src/PortFlow.ESign.Simulator --launch-profile dev

# Test Backend & Frontend
dotnet test tests/PortFlow.Tests --filter "FullyQualifiedName~ESign|FullyQualifiedName~SigningOtp"
npx.cmd vitest run src/features/esign
```

> **Phạm vi đồ án:** `PortFlow.ESign.Simulator` mô phỏng nhà cung cấp ký điện tử qua PostgreSQL + webhook HMAC + đóng dấu PDFsharp/MigraDoc (không phải chữ ký số CA có giá trị pháp lý ngoài thực tế).
