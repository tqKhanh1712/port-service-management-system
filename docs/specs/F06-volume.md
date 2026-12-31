# F06 – Sản lượng & khóa kỳ (Volume)

> **Cập nhật:** 31/12/2026 · **Nền code:** `.NET 10` (`PortFlow.Volume`) + `React 19 / TypeScript` (`src/features/volume`) · **Schema:** `volume`
> Tham chiếu: [F01](F01-identity-authz.md) · [F04](F04-contract-addendum.md) · [F05](F05-catalog-pricing.md) · [F07](F07-billing.md) · [F08](F08-esign.md) · [F10](F10-audit.md)
> Phân tích nghiệp vụ, yêu cầu, quy trình BPMN và truy vết kiểm thử: [docs/ba](../ba/README.md).

> **English summary.** Operations staff record what a customer requested and what the port actually handled. The operations lead reconciles the two, then locks and signs the period. Billing only reads locked periods and places a hold on them, so invoiced quantities cannot change. This document describes the code as it is today; section 11 lists what is not done.

## Mục lục

1. Mục tiêu và phạm vi · 2. Vai trò và quyền · 3. Phụ thuộc · 4. Quyết định thiết kế · 5. Trạng thái · 6. Quy tắc nghiệp vụ · 7. Dữ liệu · 8. API · 9. Luồng xử lý · 10. Đồng thời và toàn vẹn · 11. Giới hạn hiện tại · 12. Mã nguồn và kiểm thử

---

## 1. Mục tiêu và phạm vi

Ghi nhận sản lượng dịch vụ theo kỳ cho từng hợp đồng, đối soát số khách hàng yêu cầu với số cảng thực hiện, rồi **khóa kỳ** để Billing chỉ tính tiền trên số liệu đã chốt.

| Trong phạm vi | Ngoài phạm vi |
|---|---|
| Tạo kỳ, ghi tay, nhập CSV/XLSX, đối soát | Kết nối trực tiếp hệ thống điều hành cảng (chỉ để ngỏ `source = API`) |
| Khóa, ký xác nhận bằng OTP, mở lại có lý do | Chữ ký số có giá trị pháp lý |
| Giữ kỳ cho bảng thanh toán, biên bản PDF | Tính tiền (thuộc F07), quy đổi đơn vị tính |

## 2. Vai trò và quyền

| Vai trò | Xem | Ghi, sửa, đối soát | Nhập tệp | Khóa, ký | Mở lại | Giữ / nhả kỳ |
|---|:-:|:-:|:-:|:-:|:-:|:-:|
| `OPERATIONS` | ✔ | ✔ | ✔ | | | |
| `OPERATIONS_LEAD` | ✔ | ✔ | ✔ | ✔ | ✔ | |
| `ACCOUNTANT`, `CHIEF_ACCOUNTANT` | ✔ | | | | | ✔ |
| `DIRECTOR` | ✔ | | | | | |

Quyền tương ứng: `Volume.Read`, `Volume.Record`, `Volume.Import`, `Volume.Lock`, `Volume.ReopenPeriod`, và `PaymentSheet.Submit` cho việc giữ kỳ. Phòng Kinh doanh, Pháp chế và Quản trị không có quyền trong phân hệ này.

`OPERATIONS` từng có `Volume.Lock` trong dữ liệu ban đầu; quyền này được thu hồi bằng migration `V2026_12_13_0900` để tách người ghi số liệu khỏi người chốt số liệu.

## 3. Phụ thuộc

```mermaid
flowchart LR
    CON[F04 Contract] -->|hiệu lực, dịch vụ của hợp đồng| VOL[F06 Volume]
    PRC[F05 Catalog] -->|mã dịch vụ, đơn vị tính| VOL
    OTP[F08 E-sign] -->|OTP đã xác thực| VOL
    BIL[F07 Billing] -->|IVolumeQuery, IVolumePeriodGuard| VOL
    VOL -->|ghi trong cùng transaction| AUD[F10 Audit]
```

| Interface Volume cung cấp | Dùng để |
|---|---|
| `IVolumeQuery.GetLockedPeriodAsync` | Đọc kỳ đã khóa; kỳ chưa khóa trả `VOL_PERIOD_NOT_LOCKED` |
| `IVolumeQuery.AggregateDailyAsync`, `SumAsync` | Tổng theo dịch vụ và ngày, để nhân đúng đơn giá khi giá đổi giữa kỳ |
| `IVolumePeriodGuard.AcquireHoldAsync`, `ReleaseHoldAsync` | Giữ và nhả kỳ khi gửi duyệt bảng thanh toán |

## 4. Quyết định thiết kế

### 4.1 Chặn mở lại kỳ khi Billing đã gửi duyệt

Billing đã phụ thuộc Volume. Nếu Volume hỏi ngược Billing thì hai module phụ thuộc vòng.

| Phương án | Ưu điểm | Nhược điểm |
|---|---|---|
| A. Volume định nghĩa cổng, Billing hiện thực, Volume hỏi lúc mở lại | Không phụ thuộc vòng về mã nguồn | Có khe hở: Volume hỏi "đã gửi chưa" đúng lúc Billing đang gửi |
| B. Volume nghe sự kiện của Billing để đặt cờ | Hai bên tách rời | Phụ thuộc vòng về sự kiện, và cờ có thể đến trễ |
| **C. Volume giữ bảng `billing_hold`, Billing gọi giữ và nhả (chọn)** | Phụ thuộc một chiều; cùng transaction và cùng khóa dòng nên không có khe hở; biết chứng từ nào đang giữ kỳ | Billing phải nhớ nhả kỳ khi bảng bị trả lại hoặc bị từ chối |

Sau khi bảng thanh toán được duyệt, kỳ không được nhả. Sai sót lúc này đi theo đường bảng điều chỉnh (F07).

### 4.2 `lockSeq`

Mỗi lần khóa, `lockSeq` tăng 1. Billing lưu `lockSeq` lúc tính. Khi giữ kỳ mà số này đã khác, hệ thống trả `VOL_PERIOD_CHANGED_SINCE_CALC` và kế toán phải tính lại. Nhờ vậy không thể gửi duyệt bảng tính trên số liệu cũ.

### 4.3 Ghi nhận hai bước

| | Bước 1: `REQUEST` | Bước 2: `ACTUAL` |
|---|---|---|
| Ý nghĩa | Khách hàng yêu cầu | Cảng thực hiện |
| Liên kết | – | `parentRecordId` trỏ về yêu cầu; mỗi yêu cầu có tối đa một dòng thực tế |
| Tính tiền | Không | Có |

Dòng `ACTUAL` không có `parentRecordId` là dòng độc lập, dùng cho sản lượng phát sinh không có yêu cầu trước.

## 5. Trạng thái

```mermaid
stateDiagram-v2
    [*] --> OPEN: tạo kỳ
    OPEN --> LOCKED: khóa (không còn dòng chờ đối soát)
    LOCKED --> REOPENED: mở lại (có lý do, không bị giữ)
    REOPENED --> LOCKED: khóa lại (lockSeq + 1)
    OPEN --> [*]: xóa (chưa từng khóa, chưa có bản ghi)
```

Bản ghi có hai trạng thái: `PENDING_RECONCILE` và `CONFIRMED`. Sửa số liệu của bản ghi đã xác nhận sẽ đưa nó về `PENDING_RECONCILE`. Mọi thay đổi số liệu và mọi lần mở lại đều xóa chữ ký hiện có của kỳ.

## 6. Quy tắc nghiệp vụ

| Mã | Quy tắc | Nơi thực thi |
|---|---|---|
| VOL-01 | Hai kỳ của cùng hợp đồng không chồng ngày nhau | Ứng dụng + ràng buộc `ex_volume_period_overlap` |
| VOL-02 | Kỳ nằm trong thời hạn hợp đồng và có giao với thời gian hợp đồng thực sự có hiệu lực | Ứng dụng |
| VOL-03 | Ngày phát sinh nằm trong kỳ, đúng lúc hợp đồng có hiệu lực, và dịch vụ thuộc hợp đồng vào ngày đó | Ứng dụng; trigger kiểm tra ngày trong kỳ |
| VOL-04 | Đơn vị tính khớp danh mục; số lượng lớn hơn 0, tối đa 3 chữ số lẻ; container, TEU, chuyến, bộ phải là số nguyên | Domain |
| VOL-05 | Không khóa kỳ khi còn dòng chờ đối soát | Domain |
| VOL-06 | Kỳ đã khóa không được sửa, kể cả bằng SQL trực tiếp | Domain + trigger `fn_guard_locked`, `fn_guard_locked_period` |
| VOL-07 | Mở lại cần quyền riêng và lý do từ 10 ký tự | Phân quyền + domain |
| VOL-08 | Không mở lại kỳ đang bị bảng thanh toán giữ | Domain + khóa dòng |
| VOL-09 | Bảng thanh toán tính trên `lockSeq` cũ không được giữ kỳ | Ứng dụng |
| VOL-10 | Nhập tệp là tất cả hoặc không gì cả; cùng một tệp không được ghi hai lần | Ứng dụng + chỉ mục duy nhất cho đợt đang chờ ghi |
| VOL-11 | Billing chỉ dùng dòng `ACTUAL` đã xác nhận của kỳ đã khóa | Truy vấn |
| VOL-12 | Chỉ kỳ đã khóa mới được ký | Ứng dụng |

## 7. Dữ liệu

```mermaid
erDiagram
    VOLUME_PERIOD ||--o{ VOLUME_RECORD : "gồm"
    VOLUME_PERIOD ||--o{ BILLING_HOLD : "bị giữ bởi"
    VOLUME_PERIOD ||--o{ IMPORT_BATCH : "nhập vào"
    VOLUME_PERIOD ||--o{ PERIOD_LOCK_HISTORY : "lịch sử"
    IMPORT_BATCH |o--o{ VOLUME_RECORD : "tạo ra"
    VOLUME_RECORD |o--o| VOLUME_RECORD : "yêu cầu - thực tế"
    VOLUME_PERIOD {
        uuid id PK
        uuid contract_id "tham chiếu F04"
        uuid customer_id
        date period_from
        date period_to
        text status "OPEN, LOCKED, REOPENED"
        int lock_seq
        text signature_hash "SHA-256"
        int reopen_count
        text last_reopen_reason
    }
    VOLUME_RECORD {
        uuid id PK
        uuid period_id FK
        text record_kind "REQUEST, ACTUAL"
        uuid parent_record_id FK
        text service_code
        date occurred_on
        numeric quantity "18,3"
        text uom
        text source "MANUAL, IMPORT, API"
        text reference "số phiếu"
        text status "PENDING_RECONCILE, CONFIRMED"
        bigint version
    }
    BILLING_HOLD {
        uuid id PK
        uuid period_id FK
        uuid sheet_id "tham chiếu F07"
        int lock_seq
        timestamptz released_at
    }
    IMPORT_BATCH {
        uuid id PK
        uuid period_id FK
        char sha256
        text status "VALIDATED, COMMITTED, FAILED, DISCARDED"
        int total_rows
        int error_rows
        jsonb errors
        jsonb staged_rows
    }
    PERIOD_LOCK_HISTORY {
        bigint id PK
        uuid period_id FK
        text action "LOCK, SIGN, REOPEN, HOLD, RELEASE"
        int lock_seq
        uuid actor_id
        text reason
    }
```

DDL nằm trong `backend/db/migration/*volume*.sql`, là nguồn đúng duy nhất. Số phiếu (`reference`) là duy nhất theo kỳ, nguồn và loại bản ghi, nên gửi lại cùng số phiếu sẽ cập nhật dòng cũ thay vì tạo dòng mới.

## 8. API

Tiền tố `/api/v1`. Cột **K** là endpoint bắt buộc `Idempotency-Key`.

| Method | Đường dẫn | Quyền | K | Mô tả |
|---|---|---|:-:|---|
| GET | `/volume-periods/contracts` | Volume.Read | | Hợp đồng đang hiệu lực, không kèm giá trị tiền |
| GET, POST | `/volume-periods` | Read / Record | ✔ (POST) | Danh sách (`contractId`, `status`); tạo kỳ |
| GET, DELETE | `/volume-periods/{id}` | Read / Record | | Chi tiết; xóa kỳ trống |
| GET | `/volume-periods/{id}/records` | Volume.Read | | Phân trang, lọc theo dịch vụ, trạng thái, ngày |
| POST | `/volume-periods/{id}/records:batch` | Volume.Record | ✔ | Ghi tối đa 2.000 dòng; có dòng sai thì hủy cả lô |
| PUT | `/volume-periods/{id}/records/{recordId}` | Volume.Record | ✔ | Cần `If-Match`; thiếu trả 428 |
| DELETE | `/volume-periods/{id}/records/{recordId}` | Volume.Record | ✔ | Phải xóa dòng thực tế trước dòng yêu cầu |
| POST | `/volume-periods/{id}/records:confirm` | Volume.Record | ✔ | `{recordIds}` hoặc `{all: true}`, kèm `note` |
| POST | `/volume-periods/{id}/lock` | Volume.Lock | ✔ | Khóa và ký; cần OTP nếu bật `RequireOtp` |
| POST | `/volume-periods/{id}/sign` | Volume.Lock | ✔ | Ký lại kỳ đã khóa |
| POST | `/volume-periods/{id}/reopen` | Volume.ReopenPeriod | ✔ | `{reason}` |
| GET | `/volume-periods/{id}/summary`, `/lock-history`, `/pdf` | Volume.Read | | Tổng hợp, lịch sử khóa, biên bản |
| POST, DELETE | `/volume-periods/{id}/holds[/{sheetId}]` | PaymentSheet.Submit | ✔ | Giữ, nhả kỳ |
| POST | `/volume-periods/{id}/imports` | Volume.Import | ✔ | Kiểm tra tệp, tối đa 10 MB và 20.000 dòng |
| GET | `/volume-imports/{batchId}` | Volume.Import | | Kết quả kiểm tra từng dòng |
| POST | `/volume-imports/{batchId}/commit`, `/discard` | Volume.Import | ✔ | Ghi hoặc hủy đợt nhập |

Các cột của tệp nhập: `serviceCode`, `occurredOn`, `quantity`, `uom` (bắt buộc); `customerReportedQuantity`, `reference`, `note` (tùy chọn). Có `customerReportedQuantity` lớn hơn 0 thì hệ thống tự tạo cặp yêu cầu – thực tế.

### Mã lỗi chính

| Mã | HTTP | Khi nào |
|---|---|---|
| `VOL_PERIOD_OVERLAP` | 409 | Kỳ chồng ngày với kỳ khác của hợp đồng |
| `VOL_PERIOD_OUTSIDE_CONTRACT`, `VOL_CONTRACT_NOT_BILLABLE` | 422 | Ngoài thời hạn hoặc hợp đồng chưa có hiệu lực trong kỳ |
| `VOL_PERIOD_LOCKED` | 409 | Sửa số liệu kỳ đã khóa |
| `VOL_PENDING_RECORDS` | 409 | Khóa khi còn dòng chờ đối soát |
| `VOL_PERIOD_HELD_BY_BILLING` | 409 | Mở lại kỳ đang bị giữ |
| `VOL_PERIOD_NOT_LOCKED` | 409 | Tính tiền hoặc ký trên kỳ chưa khóa |
| `VOL_PERIOD_CHANGED_SINCE_CALC` | 409 | Giữ kỳ với `lockSeq` cũ |
| `VOL_REOPEN_REASON_REQUIRED` | 422 | Lý do dưới 10 ký tự |
| `VOL_UOM_MISMATCH`, `VOL_UNKNOWN_SERVICE`, `VOL_DATE_OUT_OF_PERIOD`, `VOL_RECORD_INVALID` | 422 | Dữ liệu bản ghi sai |
| `VOL_RECORD_VERSION_CONFLICT` | 409 | Bản ghi vừa bị người khác sửa |
| `VOL_IMPORT_DUPLICATE_FILE`, `VOL_IMPORT_NOT_VALIDATED` | 409 | Nhập trùng tệp; ghi đợt có lỗi hoặc đã ghi |

Danh sách đầy đủ: `VolumeErrors.cs`.

## 9. Luồng xử lý

### 9.1 Khóa và ký kỳ

```mermaid
sequenceDiagram
    actor L as Trưởng phòng Khai thác
    participant API as VolumeController
    participant S as VolumeService
    participant DB as PostgreSQL
    L->>API: POST /lock (Idempotency-Key, mã OTP)
    API->>API: Kiểm tra OTP đã xác thực cho kỳ này
    API->>S: LockAsync
    S->>DB: SELECT kỳ FOR UPDATE
    S->>DB: Đọc toàn bộ bản ghi
    alt Còn dòng PENDING_RECONCILE
        S-->>L: 409 VOL_PENDING_RECORDS
    else Đã đối soát hết
        S->>S: LOCKED, lockSeq + 1, tính SHA-256 của số liệu
        S->>DB: Lưu kỳ, lịch sử khóa, audit PERIOD_LOCKED
        S-->>L: 200 LOCKED
    end
```

### 9.2 Giữ kỳ và mở lại

```mermaid
sequenceDiagram
    participant B as Billing
    participant G as IVolumePeriodGuard
    participant DB as PostgreSQL
    actor L as Trưởng phòng Khai thác
    B->>G: AcquireHold(kỳ, bảng, lockSeq lúc tính)
    G->>DB: SELECT kỳ FOR UPDATE
    alt Kỳ chưa khóa hoặc lockSeq khác
        G-->>B: Từ chối, kế toán phải tính lại
    else Hợp lệ
        G->>DB: Ghi billing_hold và lịch sử HOLD
    end
    L->>DB: Mở lại kỳ: SELECT kỳ FOR UPDATE
    alt Còn hold
        DB-->>L: 409 VOL_PERIOD_HELD_BY_BILLING
    else Không còn hold
        DB-->>L: REOPENED, xóa chữ ký, lưu lý do
    end
```

### 9.3 Nhập tệp hai pha

1. **Kiểm tra**: đọc tệp, tính SHA-256, kiểm từng dòng. Có lỗi thì đợt nhập là `FAILED` và trả danh sách lỗi theo dòng, cột. Không dòng nào được ghi vào kỳ.
2. **Ghi**: chỉ đợt `VALIDATED` được ghi. Hệ thống khóa đợt nhập, kiểm tra lại kỳ, hợp đồng và danh mục, rồi ghi toàn bộ trong một transaction. Mọi dòng nhập ở trạng thái chờ đối soát.

## 10. Đồng thời và toàn vẹn

- Ghi bản ghi giữ `FOR SHARE` trên dòng kỳ; đối soát, sửa, xóa, khóa, ký, mở lại, giữ và nhả kỳ dùng `FOR UPDATE`. Vì vậy không có bản ghi nào chen vào giữa lúc đếm dòng chờ và lúc khóa.
- Hai người cùng sửa một bản ghi: người sau nhận `VOL_RECORD_VERSION_CONFLICT` nhờ cột `version`.
- Trigger và ràng buộc trong PostgreSQL là lớp bảo vệ cuối cùng, kể cả khi có người chạy SQL ngoài ứng dụng.
- Mỗi thao tác nghiệp vụ ghi audit trong cùng transaction: `PERIOD_CREATED`, `RECORD_REQUESTED`, `RECORD_ACTUAL_LINKED`, `RECORDS_BATCH_UPSERTED`, `RECORDS_CONFIRMED`, `RECORD_UPDATED`, `RECORD_DELETED`, `IMPORT_COMMITTED`, `IMPORT_DISCARDED`, `PERIOD_LOCKED`, `PERIOD_SIGNED`, `PERIOD_REOPENED`, `HOLD`, `RELEASE`, `PERIOD_DELETED`.

## 11. Giới hạn hiện tại

- Người ghi số liệu cũng xác nhận đối soát được (cùng quyền `Volume.Record`). Bước kiểm soát độc lập là lúc Trưởng phòng khóa kỳ.
- API nhận dòng thực tế độc lập ở trạng thái `CONFIRMED`; giao diện luôn gửi `PENDING_RECONCILE`.
- Kỳ không có dòng thực tế nào vẫn khóa được qua API; hiện chỉ giao diện chặn.
- Người có quyền `PaymentSheet.Submit` nhả kỳ thủ công được, kể cả khi bảng thanh toán đang chờ duyệt.
- Khóa và mở lại kỳ chưa phát sự kiện, nên kế toán không nhận thông báo.
- `RequireOtp` mặc định tắt; chỉ cấu hình phát triển bật sẵn.
- Tệp gốc không được lưu lại; hệ thống chỉ giữ tên, mã SHA-256 và kết quả kiểm tra.
- Chưa đo hiệu năng với 10.000 bản ghi một kỳ.

Đánh giá tác động và đề xuất xử lý: [phân tích khoảng trống](../ba/04-truy-vet-va-khoang-trong.md#2-phân-tích-khoảng-trống).

## 12. Mã nguồn và kiểm thử

| Phần | Vị trí |
|---|---|
| Domain, quy tắc | `backend/src/Volume/PortFlow.Volume/Domain.cs` |
| Ghi, khóa, ký, mở lại, giữ kỳ | `VolumeService.cs` |
| Đối soát, sửa, tổng hợp, truy vấn cho Billing | `VolumeExtendedService.cs` |
| Nhập tệp | `VolumeImportService.cs` |
| Giao diện | `frontend/src/features/volume` |
| Unit test | `backend/tests/PortFlow.Tests/Volume/VolumeDomainTests.cs`, `VolumeImportParsingTests.cs` |
| Test trên PostgreSQL thật | `backend/tests/PortFlow.Tests/Volume/VolumeIntegrationTests.cs` |
| Test giao diện | `frontend/src/features/volume/VolumePeriodPage.test.tsx` |
