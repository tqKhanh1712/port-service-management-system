# F06 – Sản lượng & khóa kỳ (Volume)

> **Cập nhật:** 24/12/2026 · **Nền code hiện tại:** `.NET 10` (`PortFlow.Volume`, `PortFlow.Volume.Api`) + `React 19 / TypeScript` (`src/features/volume`) · **Schema DB:** `volume`
> Tham chiếu: [F01](F01-identity-authz.md) · [F04](F04-contract-addendum.md) · [F05](F05-catalog-pricing.md) · [F07](F07-billing.md) · [F08](F08-esign.md) · [F10](F10-audit.md)

> **Cập nhật triển khai thực tế (24/12/2026 — đồng bộ code .NET 10 & React 19):**
> - **Ghi nhận sản lượng 2 bước có liên kết (`V2026_12_20_0900__volume_two_step_records.sql`, `V2026_12_20_1000__backfill_volume_two_step_records.sql`, `V2026_12_22_1000__volume_reference_unique_by_kind.sql`):**
>   - **Bước 1 (`REQUEST` – Yêu cầu KH, mã cặp `#YC-xx`):** Ghi nhận kế hoạch khách hàng đặt trước (chưa tính tiền).
>   - **Bước 2 (`ACTUAL` – Thực tế cảng thực hiện):** Gắn `parentRecordId` vào dòng Yêu cầu tương ứng (làm căn cứ tính tiền).
>   - **Dòng `Độc lập` (`ACTUAL` không `parentRecordId`):** Dùng cho dữ liệu thực tế nạp hàng loạt qua Import CSV hoặc phát sinh trực tiếp ngoài bãi; vẫn bắt buộc về trạng thái `Chờ đối soát` (`PENDING_RECONCILE`) trước khi khóa kỳ.
> - **Bảng Đối chiếu & Cảnh báo chênh lệch (`VolumePeriodPage.tsx`):** Tự động so sánh `Lần ghi 1 (KH yêu cầu)` ↔ `Lần ghi 2 (Thực tế cảng)`, tô đỏ và đếm số cặp chênh lệch, hỗ trợ bộ lọc **`Chỉ hiện dòng bị lệch`**, hiển thị người ký xác nhận đối soát và ghi chú.
> - **Phân quyền 2 cấp Khai thác & Khóa ký xác nhận OTP (`V2026_12_13_0900`, `V2026_12_22_0900`):**
>   - `OPERATIONS` (`ops01`): Xem Hợp đồng khai thác (**ẩn giá trị tiền hợp đồng**, sắp xếp hợp đồng mới nhất lên đầu), mở kỳ, nhập tay & import CSV. Không được khóa/mở lại kỳ.
>   - `OPERATIONS_LEAD` (`opslead`): Đối soát sản lượng, bấm **`Khóa & Ký xác nhận`** (1 bước tích hợp xác thực SMS OTP → tăng `lockSeq`, lưu `signatureHash` SHA-256 và in **Biên bản PDF 2 cột với khung OTP tích xanh nội bộ — KHÔNG mộc đỏ**). Không cho khóa khi còn bất kỳ dòng nào `PENDING_RECONCILE`.
>   - **Mở lại kỳ có kiểm soát:** Bắt buộc nhập lý do `≥ 10` ký tự, bị chặn nếu Billing đang giữ kỳ (`volume.billing_hold`), tự động **xóa chữ ký cũ (`period.ClearSignature()`)** và cho phép sửa (dòng bị sửa tự quay lại `PENDING_RECONCILE` bắt buộc đối soát & khóa ký lại lần mới).
> - **Import CSV (`FR-V03`, `V2026_12_14_1000`):** Kiểm tra nghiêm ngặt định dạng số thập phân (chặn dấu phẩy `2,5`), mã dịch vụ theo hợp đồng, đơn vị tính (`UOM` theo F05); cho phép hủy đợt nhập lỗi (`Hủy đợt nhập`) và nạp lại sạch sẽ.
> - *(Các mục chi tiết bên dưới giữ lại làm đặc tả nghiệp vụ & schema nền; lưu ý tên package Java `com.portflow.volume` trong tài liệu gốc tương ứng với `PortFlow.Volume` trên .NET 10.)*

<!-- GLOSSARY:BEGIN -->
> 📖 **Chú thích mã ký hiệu.** `FR` = yêu cầu chức năng · `NFR` = yêu cầu phi chức năng · `CTR` = quy tắc Hợp đồng · `PRC` = quy tắc Bảng giá · `PAY` = quy tắc Bảng thanh toán · `APR` = quy tắc Phê duyệt · `QĐ` = quyết định thiết kế · `Q` = câu hỏi mở.

<details>
<summary>Các mã dùng trong file này (12)</summary>

| Mã | Ý nghĩa |
|---|---|
| `PAY-02` | Chỉ lấy sản lượng của kỳ đã khóa. |
| `PAY-05` | Đã duyệt/đã ký/đã phát hành thì không sửa; sai thì tạo bảng điều chỉnh tham chiếu bảng gốc. |
| `FR-A03` | Sau ngày hiệu lực của phụ lục thì nghiệp vụ dùng thông tin mới |
| `FR-P05` | Danh mục dịch vụ dùng chung (mã, đơn vị tính) |
| `FR-V01` | Ghi nhận sản lượng theo kỳ |
| `FR-V02` | Sửa trước khi khóa kỳ; mở lại cần quyền đặc biệt + lý do |
| `FR-V03` | Nhập sản lượng từ file CSV/Excel |
| `NFR-01` | Toàn vẹn dữ liệu – Hồ sơ không bao giờ nhảy sang trạng thái "không hợp lệ" |
| `NFR-02` | Đồng thời – 2 người bấm duyệt cùng lúc → chỉ 1 người thành công |
| `NFR-04` | Truy vết – 100% thay đổi trạng thái có lịch sử; lịch sử không sửa/xóa được |
| `NFR-06` | Hiệu năng – Danh sách < 0,5 giây với 100 nghìn hồ sơ; tính 10 nghìn dòng sản lượng < 5 giây |
| `Q6` | Kỳ sản lượng theo tháng dương lịch? (mặc định: Có) |

</details>
<!-- GLOSSARY:END -->




---

## 1. Tổng quan

| Mục | Nội dung |
|---|---|
| Mục tiêu | Ghi nhận sản lượng dịch vụ theo kỳ cho từng hợp đồng, đối soát, **khóa kỳ** để Billing chỉ tính tiền trên số liệu đã chốt; mở lại kỳ có kiểm soát; cung cấp số liệu tổng hợp **theo ngày** để Billing nhân đúng đơn giá khi giá đổi giữa kỳ. |
| Owner | **BE5** |
| Sprint | S3 (period, record, lock/reopen) · S4 (billing hold, aggregate theo ngày cho resolver chia đoạn) · S5 (import CSV/Excel – COULD, hiệu năng) |
| Độ khó | ★★☆☆☆ (import: ★★★☆☆) |
| MoSCoW | MUST (FR-V03 import: COULD) |
| FR | FR-V01, FR-V02, FR-V03 |
| Rule | PAY-02 (chỉ lấy kỳ Locked), PAY-05 (không mở lại khi đã trình thanh toán), FR-P05 (uom theo catalog) |
| NFR | NFR-01, NFR-02 (khóa bi quan), NFR-04, NFR-06 (10k dòng) |
| QĐ liên quan | Mục 3.2 (pessimistic cho khóa kỳ), 3.5 thiết kế gốc |
| Ngoài phạm vi | Kết nối trực tiếp TOS cảng (chỉ để ngỏ `source=API`); điều hành thiết bị; quy đổi đơn vị tự động |

---

## 2. Phụ thuộc

| Cần từ | Interface | Dùng để |
|---|---|---|
| F00 | Shared kernel, idempotency, event registry, inbox | Nền |
| F01 | `CurrentUser`, `PermissionEvaluator` | `Volume.Read/Write/Lock/ReopenPeriod/Import`, scope phòng Khai thác |
| F04 Contract | `ContractQuery.getTerms(contractId)` | Kỳ phải nằm trong hiệu lực hợp đồng; hợp đồng phải Approved/Active |
| F05 Pricing | `ServiceCatalogQuery.byCodes / uomOf` | Validate mã dịch vụ & uom (FR-P05) |

| Cung cấp cho | Interface |
|---|---|
| F07 Billing | `VolumeQuery` (đọc kỳ đã khóa, tổng hợp theo ngày) và `VolumePeriodGuard` (giữ/nhả "billing hold") |
| F09 Notification, F10 Audit | `VolumePeriodLocked`, `VolumePeriodReopened`, `VolumeImportCompleted` |
| F12 AI | `VolumeQuery.history(contractId, serviceCode, n kỳ)` cho phát hiện bất thường |

```mermaid
flowchart LR
    CON[F04 Contract] -->|ContractQuery| VOL[F06 Volume]
    PRC[F05 Catalog] -->|ServiceCatalogQuery| VOL
    BIL[F07 Billing] -->|VolumeQuery · VolumePeriodGuard| VOL
    VOL -. VolumePeriodLocked/Reopened .-> NOTI[F09] & AUD[F10]
    VOL -->|history| AI[F12]
```

### 2.1 Quyết định: chặn mở lại kỳ khi Billing đã trình (tránh vòng phụ thuộc)

Yêu cầu: không cho `Reopen` nếu kỳ đã được dùng trong PaymentSheet ở trạng thái ≥ Submitted. Billing đã phụ thuộc Volume (`billing → volume.api`), nên Volume **không được** gọi Billing (vòng phụ thuộc, `ApplicationModules.verify()` sẽ fail).

| Phương án | Mô tả | Đánh giá |
|---|---|---|
| A. SPI ngược | Volume định nghĩa `BillingUsagePort` trong `volume.api`, Billing implement; Volume hỏi lúc reopen | Không vòng phụ thuộc, nhưng có race: reopen hỏi "chưa submit" đúng lúc Billing đang submit; phải đặt giao thức khóa giữa 2 module |
| B. Lắng nghe event Billing | Volume nghe `PaymentSheetSubmitted/Rejected` để cập nhật cờ | Volume phải import event của Billing → vòng phụ thuộc; bất đồng bộ nên có cửa sổ sai |
| **C. Billing hold (chọn)** | Volume sở hữu dữ liệu "kỳ đang bị giữ bởi chứng từ nào". Billing gọi `VolumePeriodGuard.acquireHold(periodId, sheetId, expectedLockSeq)` khi submit, `releaseHold` khi sheet về trạng thái sửa được/bị từ chối. Reopen bị chặn khi còn hold. | **Một chiều phụ thuộc** (billing → volume.api), dữ liệu nằm ở module chịu trách nhiệm, đồng bộ trong **cùng transaction** và **cùng khóa hàng** `volume_period` ⇒ không race. Có audit "ai giữ kỳ". |

Đánh đổi của C: Billing phải nhớ gọi `releaseHold` ở các chuyển tiếp Submitted→Revision / Submitted→Rejected (có integration test bắt). Hold **không bao giờ** được nhả sau Approved/Signed/Issued → kỳ đó vĩnh viễn không mở lại, sai sót đi đường hồ sơ điều chỉnh (PAY-05).

Bổ sung `lock_seq`: mỗi lần khóa kỳ tăng 1. Billing lưu `lockSeq` lúc tính; khi submit, `acquireHold` so sánh — nếu kỳ đã bị mở/khóa lại sau khi tính thì trả `VOL_PERIOD_CHANGED_SINCE_CALC` ⇒ Billing buộc recalculate. Đây là cách chặn "bảng thanh toán tính trên số liệu cũ".

---

## 3. Thiết kế domain

### 3.1 Class diagram

```mermaid
classDiagram
    class VolumePeriod {
        +UUID id
        +UUID contractId
        +UUID customerId
        +DateRange period
        +PeriodStatus status
        +int lockSeq
        +Instant lockedAt
        +UUID lockedBy
        +int reopenCount
        +String lastReopenReason
        +long version
        +addRecords(List~RecordInput~, catalog)
        +updateRecord(id, input)
        +removeRecord(id)
        +confirmRecords(ids)
        +lock(user, clock)
        +reopen(user, reason, holds)
        +acquireHold(sheetId, expectedLockSeq)
        +releaseHold(sheetId)
    }
    class VolumeRecord {
        +UUID id
        +String serviceCode
        +LocalDate occurredOn
        +Quantity quantity
        +Uom uom
        +RecordSource source
        +UUID importBatchId
        +String reference
        +RecordStatus status
        +String note
    }
    class BillingHold {
        +UUID periodId
        +UUID sheetId
        +int lockSeq
        +Instant acquiredAt
        +Instant releasedAt
    }
    class ImportBatch {
        +UUID id
        +UUID periodId
        +String fileName
        +String sha256
        +ImportStatus status
        +int totalRows
        +int errorRows
        +List~RowError~ errors
        +validate()
        +commit()
    }
    class PeriodStatus {
        <<enumeration>>
        OPEN
        LOCKED
        REOPENED
    }
    class RecordStatus {
        <<enumeration>>
        PENDING_RECONCILE
        CONFIRMED
    }
    class RecordSource {
        <<enumeration>>
        MANUAL
        IMPORT
        API
    }
    VolumePeriod "1" *-- "*" VolumeRecord
    VolumePeriod "1" *-- "*" BillingHold
    VolumePeriod "1" --> "*" ImportBatch
    VolumePeriod --> PeriodStatus
    VolumeRecord --> RecordStatus
    VolumeRecord --> RecordSource
```

> `VolumeRecord` được nạp qua repository riêng chứ **không** load cả collection vào aggregate khi kỳ có 10k dòng; aggregate `VolumePeriod` giữ bất biến về trạng thái, còn bất biến "record chỉ sửa khi kỳ mở" được kiểm tra bằng cách luôn khóa/đọc `VolumePeriod` trước khi ghi record (`VolumeRecordService` không có đường ghi nào bỏ qua period).

### 3.2 Máy trạng thái kỳ

```mermaid
stateDiagram-v2
    [*] --> OPEN: create period
    OPEN --> LOCKED: lock (không còn PENDING_RECONCILE)
    LOCKED --> REOPENED: reopen(reason) · cần Volume.ReopenPeriod · không có billing hold
    REOPENED --> LOCKED: lock (lockSeq+1)
    note right of LOCKED
        Billing chỉ đọc kỳ LOCKED (PAY-02)
        Có hold (sheet ≥ Submitted) ⇒ không reopen
    end note
```

| Từ \ Đến | OPEN | LOCKED | REOPENED |
|---|---|---|---|
| OPEN | – | ✔ lock | ✘ |
| LOCKED | ✘ | – | ✔ reopen |
| REOPENED | ✘ | ✔ lock | – |

Thao tác record (thêm/sửa/xóa/confirm) chỉ khi `OPEN` hoặc `REOPENED` → ngược lại `VOL_PERIOD_LOCKED` (409). Không xóa kỳ đã từng khóa (`lockSeq > 0`); kỳ OPEN chưa có record có thể xóa.

### 3.3 Record status

- `PENDING_RECONCILE`: mặc định khi import hoặc khi Khai thác đánh dấu "cần kiểm tra"; nhập tay có thể tạo thẳng `CONFIRMED`.
- `lock()` chặn nếu còn record `PENDING_RECONCILE` → `VOL_PENDING_RECORDS` kèm số lượng.

---

## 4. Mô hình dữ liệu

```mermaid
erDiagram
    VOLUME_PERIOD ||--o{ VOLUME_RECORD : contains
    VOLUME_PERIOD ||--o{ BILLING_HOLD : "held by"
    VOLUME_PERIOD ||--o{ IMPORT_BATCH : "imported into"
    IMPORT_BATCH ||--o{ VOLUME_RECORD : produced
    VOLUME_PERIOD ||--o{ PERIOD_LOCK_HISTORY : logs
    VOLUME_PERIOD {
        uuid id PK
        uuid contract_id
        uuid customer_id
        date period_from
        date period_to
        text status
        int lock_seq
        timestamptz locked_at
        uuid locked_by
        int reopen_count
        text last_reopen_reason
        bigint version
    }
    VOLUME_RECORD {
        uuid id PK
        uuid period_id FK
        text service_code
        date occurred_on
        numeric quantity
        text uom
        text source
        uuid import_batch_id FK
        text reference
        text status
        text note
    }
    BILLING_HOLD {
        uuid id PK
        uuid period_id FK
        uuid sheet_id
        int lock_seq
        timestamptz acquired_at
        timestamptz released_at
    }
    IMPORT_BATCH {
        uuid id PK
        uuid period_id FK
        text file_name
        text sha256
        text status
        int total_rows
        int error_rows
        jsonb errors
    }
    PERIOD_LOCK_HISTORY {
        bigint id PK
        uuid period_id FK
        text action
        int lock_seq
        uuid actor_id
        text reason
        timestamptz at
    }
```

### 4.1 Flyway `V2026_11_02_0900__volume_init.sql` (S3)

```sql
CREATE SCHEMA IF NOT EXISTS volume;
CREATE EXTENSION IF NOT EXISTS btree_gist;

CREATE TABLE volume.volume_period (
    id                  uuid PRIMARY KEY,
    contract_id         uuid NOT NULL,              -- tham chiếu logic contract.contract
    customer_id         uuid NOT NULL,              -- denormalize để lọc theo KH/phòng ban
    period_from         date NOT NULL,
    period_to           date NOT NULL,
    status              text NOT NULL DEFAULT 'OPEN' CHECK (status IN ('OPEN','LOCKED','REOPENED')),
    lock_seq            int  NOT NULL DEFAULT 0,
    locked_at           timestamptz,
    locked_by           uuid,
    reopen_count        int  NOT NULL DEFAULT 0,
    last_reopen_reason  text,
    created_at          timestamptz NOT NULL DEFAULT now(),
    created_by          uuid,
    updated_at          timestamptz,
    updated_by          uuid,
    version             bigint NOT NULL DEFAULT 0,
    CONSTRAINT ck_vp_range  CHECK (period_from <= period_to),
    CONSTRAINT ck_vp_locked CHECK (status <> 'LOCKED' OR (locked_at IS NOT NULL AND locked_by IS NOT NULL)),
    CONSTRAINT uq_vp_contract_range UNIQUE (contract_id, period_from, period_to),
    -- Không cho 2 kỳ chồng nhau trong cùng hợp đồng (sản lượng không bị đếm 2 lần)
    CONSTRAINT ex_vp_overlap EXCLUDE USING gist (
        contract_id WITH =,
        daterange(period_from, period_to, '[]') WITH &&
    )
);
CREATE INDEX ix_vp_status ON volume.volume_period (status, period_to);
CREATE INDEX ix_vp_customer ON volume.volume_period (customer_id, period_from DESC);

CREATE TABLE volume.import_batch (
    id           uuid PRIMARY KEY,
    period_id    uuid NOT NULL REFERENCES volume.volume_period(id),
    file_name    text NOT NULL,
    sha256       char(64) NOT NULL,
    storage_key  text,                                   -- file gốc lưu MinIO
    status       text NOT NULL CHECK (status IN ('VALIDATED','COMMITTED','FAILED','DISCARDED')),
    total_rows   int  NOT NULL DEFAULT 0,
    error_rows   int  NOT NULL DEFAULT 0,
    errors       jsonb NOT NULL DEFAULT '[]'::jsonb,     -- [{row, column, code, message, raw}]
    staged_rows  jsonb,                                  -- dòng hợp lệ chờ commit (xóa sau commit)
    created_at   timestamptz NOT NULL DEFAULT now(),
    created_by   uuid,
    committed_at timestamptz,
    CONSTRAINT uq_ib_period_file UNIQUE (period_id, sha256) -- chống import trùng một file
);

CREATE TABLE volume.volume_record (
    id               uuid PRIMARY KEY,
    period_id        uuid NOT NULL REFERENCES volume.volume_period(id),
    service_code     text NOT NULL,
    occurred_on      date NOT NULL,
    quantity         numeric(18,3) NOT NULL CHECK (quantity > 0),
    uom              text NOT NULL,
    source           text NOT NULL CHECK (source IN ('MANUAL','IMPORT','API')),
    import_batch_id  uuid REFERENCES volume.import_batch(id),
    reference        text,                               -- số phiếu/EIR/booking từ hệ thống cảng
    status           text NOT NULL DEFAULT 'CONFIRMED' CHECK (status IN ('PENDING_RECONCILE','CONFIRMED')),
    note             text,
    created_at       timestamptz NOT NULL DEFAULT now(),
    created_by       uuid,
    updated_at       timestamptz,
    updated_by       uuid,
    version          bigint NOT NULL DEFAULT 0,
    CONSTRAINT ck_vr_import CHECK ((source = 'IMPORT') = (import_batch_id IS NOT NULL))
);
-- Idempotent upsert theo chứng từ nguồn
CREATE UNIQUE INDEX uq_vr_reference ON volume.volume_record (period_id, source, reference) WHERE reference IS NOT NULL;
-- Phục vụ aggregate theo ngày cho Billing
CREATE INDEX ix_vr_agg ON volume.volume_record (period_id, service_code, occurred_on) INCLUDE (quantity);
CREATE INDEX ix_vr_pending ON volume.volume_record (period_id) WHERE status = 'PENDING_RECONCILE';

CREATE TABLE volume.billing_hold (
    id           uuid PRIMARY KEY,
    period_id    uuid NOT NULL REFERENCES volume.volume_period(id),
    sheet_id     uuid NOT NULL,                          -- tham chiếu logic billing.payment_sheet
    lock_seq     int  NOT NULL,
    acquired_at  timestamptz NOT NULL DEFAULT now(),
    released_at  timestamptz
);
CREATE UNIQUE INDEX uq_bh_active ON volume.billing_hold (period_id, sheet_id) WHERE released_at IS NULL;

CREATE TABLE volume.period_lock_history (
    id         bigserial PRIMARY KEY,
    period_id  uuid NOT NULL REFERENCES volume.volume_period(id),
    action     text NOT NULL CHECK (action IN ('LOCK','REOPEN','HOLD','RELEASE')),
    lock_seq   int  NOT NULL,
    actor_id   uuid,
    reason     text,
    ref_id     uuid,                                     -- sheet_id cho HOLD/RELEASE
    at         timestamptz NOT NULL DEFAULT now()
);
```

> Ràng buộc "record có `occurred_on` trong kỳ" và "chỉ ghi khi kỳ không LOCKED" kiểm ở domain (khóa period trước khi ghi). Tùy chọn phòng thủ thêm: trigger `BEFORE INSERT/UPDATE/DELETE ON volume_record` kiểm `period.status <> 'LOCKED'` – BE5 quyết trong S3, mặc định **có** trigger vì đây là dữ liệu tiền.

```sql
-- V2026_11_02_0905__volume_guard_trigger.sql
CREATE FUNCTION volume.fn_guard_locked() RETURNS trigger AS $$
DECLARE s text; pf date; pt date;
BEGIN
  SELECT status, period_from, period_to INTO s, pf, pt
    FROM volume.volume_period WHERE id = COALESCE(NEW.period_id, OLD.period_id);
  IF s = 'LOCKED' THEN
    RAISE EXCEPTION 'period locked' USING ERRCODE = 'P0001', CONSTRAINT = 'vol_period_locked';
  END IF;
  IF TG_OP <> 'DELETE' AND (NEW.occurred_on < pf OR NEW.occurred_on > pt) THEN
    RAISE EXCEPTION 'occurred_on out of period' USING ERRCODE = '23514', CONSTRAINT = 'ck_vr_in_period';
  END IF;
  RETURN COALESCE(NEW, OLD);
END $$ LANGUAGE plpgsql;

CREATE TRIGGER tg_vr_guard BEFORE INSERT OR UPDATE OR DELETE ON volume.volume_record
  FOR EACH ROW EXECUTE FUNCTION volume.fn_guard_locked();
```

---

## 5. API

Prefix `/api/v1`. Quyền: `Volume.Read`, `Volume.Write`, `Volume.Lock`, `Volume.ReopenPeriod`, `Volume.Import`.

| Method | Path | Quyền | Idem. | Mô tả |
|---|---|---|---|---|
| GET | `/volume-periods?contractId&customerId&status&from&to&page&size` | Volume.Read | | Danh sách kỳ |
| POST | `/volume-periods` | Volume.Write | ✔ | Tạo kỳ `{contractId, periodFrom, periodTo}` (mặc định theo tháng – Q6) |
| GET | `/volume-periods/{id}` | Volume.Read | | Chi tiết + tổng theo dịch vụ + số record pending + holds |
| DELETE | `/volume-periods/{id}` | Volume.Write | | Chỉ OPEN, `lockSeq=0`, không có record |
| GET | `/volume-periods/{id}/records?serviceCode&status&from&to&page&size` | Volume.Read | | Danh sách record |
| POST | `/volume-periods/{id}/records:batch` | Volume.Write | ✔ | Upsert hàng loạt (≤ 2.000 dòng/lần) |
| PUT | `/volume-periods/{id}/records/{recordId}` | Volume.Write | | Sửa 1 record (`If-Match`) |
| DELETE | `/volume-periods/{id}/records/{recordId}` | Volume.Write | | Xóa record |
| POST | `/volume-periods/{id}/records:confirm` | Volume.Write | ✔ | Chuyển PENDING → CONFIRMED `{recordIds | all:true}` |
| POST | `/volume-periods/{id}/lock` | Volume.Lock | ✔ | Khóa kỳ |
| POST | `/volume-periods/{id}/reopen` | Volume.ReopenPeriod | ✔ | Mở lại `{reason}` (bắt buộc ≥ 10 ký tự) |
| GET | `/volume-periods/{id}/summary?granularity=DAY\|PERIOD` | Volume.Read | | Tổng hợp theo dịch vụ (và theo ngày) |
| GET | `/volume-periods/{id}/lock-history` | Volume.Read | | Lịch sử khóa/mở/hold |
| POST | `/volume-periods/{id}/imports` (multipart) | Volume.Import | ✔ | Upload + validate (dry-run) → `ImportBatch VALIDATED/FAILED` |
| GET | `/volume-imports/{batchId}` | Volume.Import | | Báo cáo lỗi từng dòng |
| POST | `/volume-imports/{batchId}/commit` | Volume.Import | ✔ | Ghi các dòng đã validate |
| POST | `/volume-imports/{batchId}/discard` | Volume.Import | ✔ | Bỏ batch |

### 5.1 Ví dụ

**POST `/volume-periods/{id}/records:batch`**
```json
{
  "mode": "UPSERT",
  "records": [
    { "serviceCode": "LIFT-CONT20", "occurredOn": "2026-10-03", "quantity": 42, "uom": "CONT20", "reference": "EIR-881203", "status": "CONFIRMED" },
    { "serviceCode": "STO-CONT-DAY", "occurredOn": "2026-10-03", "quantity": 310, "uom": "CONT_DAY", "reference": "YARD-20261003" },
    { "serviceCode": "TRUCK-TRIP", "occurredOn": "2026-10-35", "quantity": 4, "uom": "TRIP" }
  ]
}
```
→ `422` (toàn bộ batch rollback nếu có lỗi – all-or-nothing)
```json
{
  "type": "https://portflow/errors/validation", "title": "Dữ liệu sản lượng không hợp lệ", "status": 422,
  "errorCode": "VOL_RECORD_INVALID", "correlationId": "c0ffee...",
  "errors": [ { "index": 2, "field": "occurredOn", "code": "VOL_DATE_OUT_OF_PERIOD", "message": "Ngày 2026-10-35 không hợp lệ hoặc ngoài kỳ 01/10–31/10" } ]
}
```
→ thành công `200`: `{ "inserted": 2, "updated": 0, "periodTotals": [{ "serviceCode": "LIFT-CONT20", "quantity": 42.000, "uom": "CONT20" }] }`

**POST `/volume-periods/{id}/lock`** → `200`
```json
{ "id": "...", "status": "LOCKED", "lockSeq": 1, "lockedAt": "2026-11-01T02:15:00Z", "lockedBy": { "id": "...", "name": "Nguyễn Văn KT" },
  "totals": [ { "serviceCode": "LIFT-CONT20", "quantity": 1260.000, "uom": "CONT20" } ] }
```
Lỗi khi còn pending: `409 VOL_PENDING_RECORDS` với `detail: "Còn 17 dòng chờ đối soát"`, `args.pendingCount=17`.

**POST `/volume-periods/{id}/reopen`** `{ "reason": "Cảng gửi bổ sung 12 EIR ngày 30/10" }`
→ `409 VOL_PERIOD_HELD_BY_BILLING` nếu còn hold: `args.sheets=[{"sheetId":"...","number":"BTT-2026-10-001"}]`.

**GET `/volume-periods/{id}/summary?granularity=DAY`**
```json
{ "periodId": "...", "status": "LOCKED", "lockSeq": 1,
  "services": [ { "serviceCode": "STO-CONT-DAY", "uom": "CONT_DAY", "total": 9455.000,
                  "daily": [ { "date": "2026-10-01", "quantity": 301.000 }, { "date": "2026-10-02", "quantity": 298.000 } ] } ] }
```

### 5.2 Mã lỗi

| Code | HTTP | Khi nào |
|---|---|---|
| `VOL_PERIOD_NOT_FOUND` | 404 | |
| `VOL_PERIOD_OVERLAP` | 409 | Tạo kỳ chồng kỳ khác của cùng hợp đồng (EXCLUDE 23P01) |
| `VOL_PERIOD_OUTSIDE_CONTRACT` | 422 | Kỳ ngoài hiệu lực hợp đồng |
| `VOL_CONTRACT_NOT_BILLABLE` | 422 | Hợp đồng không ở Approved/Active |
| `VOL_PERIOD_LOCKED` | 409 | Ghi record khi kỳ LOCKED (domain hoặc trigger) |
| `VOL_INVALID_TRANSITION` | 409 | Lock kỳ đã LOCKED, reopen kỳ OPEN… |
| `VOL_PENDING_RECORDS` | 409 | Lock khi còn PENDING_RECONCILE |
| `VOL_PERIOD_HELD_BY_BILLING` | 409 | Reopen khi còn billing hold |
| `VOL_REOPEN_REASON_REQUIRED` | 422 | Thiếu/ngắn lý do |
| `VOL_PERIOD_NOT_LOCKED` | 409 | Billing đọc kỳ chưa khóa (PAY-02) |
| `VOL_PERIOD_CHANGED_SINCE_CALC` | 409 | `acquireHold` với `lockSeq` cũ |
| `VOL_RECORD_INVALID` | 422 | Batch có lỗi (chi tiết trong `errors[]`) |
| `VOL_UNKNOWN_SERVICE` | 422 | Mã dịch vụ không có/không active |
| `VOL_UOM_MISMATCH` | 422 | uom ≠ catalog (FR-P05) |
| `VOL_DATE_OUT_OF_PERIOD` | 422 | `occurredOn` ngoài kỳ |
| `VOL_QUANTITY_INVALID` | 422 | ≤ 0 hoặc > 3 chữ số thập phân |
| `VOL_DUPLICATE_REFERENCE` | 409 | Trùng `reference` trong batch (mode INSERT) |
| `VOL_BATCH_TOO_LARGE` | 413 | > 2.000 dòng/request |
| `VOL_IMPORT_DUPLICATE_FILE` | 409 | Import lại cùng file (sha256) |
| `VOL_IMPORT_NOT_VALIDATED` | 409 | Commit batch không ở VALIDATED |

---

## 6. Luồng xử lý

### 6.1 Ghi nhận & khóa kỳ

```mermaid
sequenceDiagram
    actor KT as Khai thác
    participant API as Volume API
    participant S as VolumeRecordService
    participant CAT as ServiceCatalogQuery
    participant P as VolumePeriod
    participant DB as PostgreSQL
    KT->>API: POST /volume-periods/{id}/records:batch
    API->>S: BatchUpsertCommand
    S->>DB: SELECT period FOR SHARE (chặn lock song song)
    S->>P: guard status ∈ {OPEN, REOPENED}
    S->>CAT: byCodes(codes) → uom, active
    S->>S: validate từng dòng (uom, ngày trong kỳ, qty > 0)
    S->>DB: INSERT ... ON CONFLICT (period_id, source, reference) DO UPDATE (JDBC batch 500)
    S-->>KT: 200 {inserted, updated, totals}
    KT->>API: POST /volume-periods/{id}/lock (Idempotency-Key)
    API->>S: LockPeriodCommand
    S->>DB: SELECT period FOR UPDATE
    S->>DB: SELECT count(*) WHERE status='PENDING_RECONCILE'
    S->>P: lock(user) → LOCKED, lockSeq+1
    S->>DB: UPDATE period · INSERT lock_history · audit · outbox(VolumePeriodLocked)
    S-->>KT: 200 LOCKED
    Note over DB: Event → F09 thông báo Kế toán "có thể lập bảng thanh toán"
```

> Ghi record giữ `FOR SHARE` trên period, còn lock giữ `FOR UPDATE` ⇒ hai việc loại trừ nhau: không record nào chen vào giữa lúc đếm pending và lúc chuyển LOCKED.

### 6.2 Billing giữ kỳ & chặn mở lại

```mermaid
sequenceDiagram
    participant B as Billing (submit sheet)
    participant G as VolumePeriodGuard
    participant DB as PostgreSQL
    actor KT as Khai thác
    participant API as Volume API
    B->>G: acquireHold(periodId, sheetId, lockSeqAtCalc=1)
    G->>DB: SELECT period FOR UPDATE
    alt status ≠ LOCKED hoặc lockSeq ≠ 1
        G-->>B: VOL_PERIOD_CHANGED_SINCE_CALC → Billing yêu cầu recalculate
    else hợp lệ
        G->>DB: INSERT billing_hold · lock_history(HOLD)
        G-->>B: OK (cùng transaction submit)
    end
    KT->>API: POST /volume-periods/{id}/reopen {reason}
    API->>DB: SELECT period FOR UPDATE (chờ nếu Billing đang giữ khóa hàng)
    API->>DB: SELECT billing_hold WHERE released_at IS NULL
    API-->>KT: 409 VOL_PERIOD_HELD_BY_BILLING [BTT-2026-10-001]
    Note over B,G: Sheet bị Reject / Revision → Billing gọi releaseHold → reopen được
```

### 6.3 Mở lại kỳ hợp lệ

```mermaid
sequenceDiagram
    actor TP as Trưởng Khai thác (Volume.ReopenPeriod)
    participant S as PeriodLockService
    participant P as VolumePeriod
    participant DB as PostgreSQL
    TP->>S: reopen(periodId, "Bổ sung 12 EIR ngày 30/10")
    S->>DB: SELECT period FOR UPDATE; SELECT active holds
    S->>P: reopen(user, reason, holds=∅) → REOPENED, reopenCount+1
    S->>DB: UPDATE · lock_history(REOPEN, reason) · audit · outbox(VolumePeriodReopened)
    S-->>TP: 200 REOPENED
    Note over S: Bảng thanh toán Calculated (chưa submit) trên kỳ này sẽ bị chặn submit<br/>vì lockSeq đã đổi khi khóa lại → buộc recalculate
```

### 6.4 Import CSV/Excel (COULD, hai pha)

```mermaid
sequenceDiagram
    actor KT as Khai thác
    participant API as Import API
    participant I as VolumeImportService
    participant MINIO as MinIO
    participant DB as PostgreSQL
    KT->>API: POST /volume-periods/{id}/imports (file.xlsx)
    API->>I: kiểm MIME, ≤ 10MB, sha256
    I->>MINIO: lưu file gốc
    I->>I: parse (Apache POI streaming / Commons CSV), validate từng dòng như batch API
    I->>DB: INSERT import_batch(VALIDATED|FAILED, errors[], staged_rows)
    I-->>KT: 201 {batchId, totalRows, errorRows, errors[0..200]}
    KT->>API: POST /volume-imports/{batchId}/commit
    I->>DB: SELECT period FOR SHARE; re-check status
    I->>DB: INSERT records (source=IMPORT, status=PENDING_RECONCILE, import_batch_id) · batch COMMITTED
    I-->>KT: 200 {inserted, updated}
```

---

## 7. Sự kiện

**Phát ra** (`com.portflow.volume.api.events`, kèm `EventMetadata`):

| Event | Khi nào | Payload |
|---|---|---|
| `VolumePeriodLocked` | lock | periodId, contractId, customerId, periodFrom, periodTo, lockSeq, actorId, totals[{serviceCode, quantity, uom}] |
| `VolumePeriodReopened` | reopen | periodId, contractId, lockSeq, actorId, reason |
| `VolumeImportCompleted` | commit import | batchId, periodId, inserted, updated |

Người nhận chính: F09 (Kế toán khi Locked; Kế toán + người tạo sheet Calculated khi Reopened), F10 (audit), F12 (dữ liệu bất thường).

**Tiêu thụ:** không có event bắt buộc. (Tùy chọn S5: nghe `ContractActivated` để tự tạo kỳ tháng đầu.)

---

## 8. Business rules & validation

| Rule | Nội dung | Nơi thực thi | Cách test |
|---|---|---|---|
| FR-V01 | Record gắn kỳ ⇒ gắn hợp đồng/khách hàng; dịch vụ thuộc catalog | Domain + validator | Unit |
| FR-P05 | `uom` record = uom catalog | `VolumeRecordValidator` | Unit: CONT20 vs TEU → lỗi |
| FR-V02a | Thêm/sửa/xóa chỉ khi OPEN/REOPENED | Domain + trigger `fn_guard_locked` | Integration: UPDATE SQL thô khi LOCKED → lỗi |
| FR-V02b | Reopen cần `Volume.ReopenPeriod` + lý do ≥ 10 ký tự | `@PreAuthorize` + domain | Integration 403/422 |
| PAY-05 | Không reopen khi có billing hold | Domain (`reopen(holds)`) | Integration §6.2 |
| PAY-02 | Billing chỉ đọc kỳ LOCKED | `VolumeQuery.getLockedPeriod` | Unit/Integration |
| VOL-X1 | Kỳ không chồng nhau trong 1 hợp đồng | EXCLUDE `ex_vp_overlap` | Integration |
| VOL-X2 | Kỳ nằm trong hiệu lực hợp đồng; hợp đồng Approved/Active | Application qua `ContractQuery` | Unit |
| VOL-X3 | Lock khi không còn PENDING_RECONCILE | Domain | Unit |
| VOL-X4 | `occurredOn ∈ [periodFrom, periodTo]` | Domain + trigger | Unit |
| VOL-X5 | `quantity > 0`, tối đa 3 chữ số thập phân | Bean Validation + CHECK | Unit |
| VOL-X6 | Upsert idempotent theo `(period, source, reference)` | Unique index | Integration: gửi lại batch → không nhân đôi |
| VOL-X7 | `lockSeq` tăng mỗi lần khóa; Billing hold kiểm `lockSeq` | Domain | Unit |
| FR-V03 | Import báo lỗi từng dòng, all-or-nothing khi commit, không import trùng file | `VolumeImportService` | Integration với file mẫu lỗi |

---

## 9. Đồng thời, bảo mật, hiệu năng

**Đồng thời**
- Giao thức khóa trên hàng `volume_period`: ghi record = `FOR SHARE`; lock/reopen/acquireHold/releaseHold = `FOR UPDATE`. Mọi thao tác đổi trạng thái kỳ đều đi qua khóa này ⇒ tuần tự hóa tự nhiên, không cần serializable.
- Billing tạo bảng thanh toán đọc kỳ bằng `getLockedPeriod(id, LockMode.SHARE)` trong transaction của nó (PAY-02, thiết kế 6.1 "GetLocked FOR UPDATE" – dùng SHARE là đủ vì chỉ cần chặn reopen, cho phép nhiều sheet đọc song song).
- `@Version` cho sửa từng record (`If-Match`).

**Bảo mật**
- Scope: Khai thác thấy kỳ của mọi hợp đồng (vận hành tập trung); KD chỉ đọc kỳ của khách hàng phòng mình; Kế toán đọc tất cả.
- `Volume.ReopenPeriod` chỉ gán Trưởng phòng Khai thác; Admin hệ thống không có.
- Import: kiểm MIME thật (Apache Tika), giới hạn 10 MB / 20.000 dòng, không đánh giá công thức Excel (đọc giá trị cache), chống CSV injection khi xuất báo cáo lỗi (escape `=+-@`).

**Hiệu năng (NFR-06 – 10k record)**
- Batch insert: `hibernate.jdbc.batch_size=500`, `order_inserts=true`, id UUIDv7 sinh ở app (không dùng IDENTITY để không vô hiệu batch); với upsert dùng `JdbcClient` + `INSERT … ON CONFLICT` batch. Mục tiêu 10k dòng < 3 s.
- Aggregate cho Billing: 1 câu SQL `GROUP BY service_code, occurred_on` dùng `ix_vr_agg` (index-only scan nhờ `INCLUDE (quantity)`), ≤ (số dịch vụ × 31) dòng, < 100 ms cho 10k record.
- Danh sách record phân trang keyset theo `(occurred_on, id)`.

---

## 10. Cấu trúc package & class chính

```
com.portflow.volume
├── api/
│   ├── VolumeQuery.java
│   ├── VolumePeriodGuard.java
│   ├── dto/ LockedPeriodView, DailyQuantity, ServiceTotal, HoldRef
│   └── events/ VolumePeriodLocked, VolumePeriodReopened, VolumeImportCompleted
├── domain/ VolumePeriod, VolumeRecord, BillingHold, PeriodStatus, RecordStatus, RecordSource, PeriodTransitions
├── application/
│   ├── PeriodService (create/delete), VolumeRecordService (batch upsert, confirm)
│   ├── PeriodLockService (lock, reopen), VolumePeriodGuardImpl
│   ├── VolumeRecordValidator, VolumeImportService (parser CSV/XLSX)
│   └── query/ VolumeQueryImpl, PeriodQueryService
├── infrastructure/ jpa/…, jdbc/VolumeRecordBatchWriter, jdbc/VolumeAggregateDao
└── web/ VolumePeriodController, VolumeRecordController, VolumeImportController
```

```java
public interface VolumeQuery {
    /** PAY-02. Ném VOL_PERIOD_NOT_LOCKED nếu kỳ chưa LOCKED. Giữ khóa SHARE tới hết transaction của caller. */
    LockedPeriodView getLockedPeriod(UUID periodId);           // id, contractId, customerId, DateRange, lockSeq
    /** Tổng theo (dịch vụ, ngày) – Billing gộp theo PriceSegment.range để nhân đúng đơn giá khi giá đổi giữa kỳ. */
    List<DailyQuantity> aggregateDaily(UUID periodId);         // serviceCode, uom, date, quantity
    /** Tiện ích: tổng của 1 dịch vụ trong 1 khoảng ngày (con của kỳ). */
    BigDecimal sum(UUID periodId, String serviceCode, DateRange range);
    List<ServiceTotal> history(UUID contractId, String serviceCode, int lastNPeriods);   // cho F12
}

public interface VolumePeriodGuard {
    /** Gọi trong transaction submit của Billing. Ném VOL_PERIOD_CHANGED_SINCE_CALC nếu lockSeq lệch. */
    void acquireHold(UUID periodId, UUID sheetId, int expectedLockSeq);
    /** Gọi khi sheet Submitted → Revision/Rejected. Idempotent. */
    void releaseHold(UUID periodId, UUID sheetId);
}
```

**Cách Billing dùng (khớp với F05 `PriceSegment`):**
```java
var daily = volumeQuery.aggregateDaily(periodId);
for (PriceSegment seg : resolution.segments()) {
    BigDecimal qty = daily.stream()
        .filter(d -> d.serviceCode().equals(seg.serviceCode()) && seg.range().contains(d.date()))
        .map(DailyQuantity::quantity).reduce(BigDecimal.ZERO, BigDecimal::add);
    // → 1 dòng PaymentSheetLine: qty × seg.unitPrice() (snapshot)
}
```

---

## 11. Test plan & tiêu chí nghiệm thu

### 11.1 Unit
- Ma trận chuyển trạng thái kỳ (3×3) hợp lệ/không hợp lệ.
- `lock` khi còn pending → lỗi; `lockSeq` tăng mỗi lần khóa.
- `reopen` thiếu lý do / còn hold → lỗi.
- `acquireHold` với lockSeq lệch / kỳ không LOCKED → lỗi; `releaseHold` idempotent.
- Validator: uom lệch, dịch vụ inactive, ngày ngoài kỳ, qty ≤ 0, qty 4 chữ số thập phân.
- Parser import: CSV UTF-8 BOM, XLSX ngày dạng số serial, dòng trống, cột thiếu.

### 11.2 Integration (Testcontainers)
- I01 EXCLUDE: tạo kỳ 01–31/10 rồi 15/10–15/11 cùng hợp đồng → `VOL_PERIOD_OVERLAP`.
- I02 Trigger: UPDATE record bằng SQL thô khi kỳ LOCKED → lỗi; INSERT ngày ngoài kỳ → lỗi.
- I03 Race lock vs ghi: 1 thread lock, 1 thread batch insert đồng thời → hoặc insert xong trước rồi lock (đếm đúng), hoặc insert nhận `VOL_PERIOD_LOCKED`; không bao giờ có record mới trong kỳ LOCKED.
- I04 Race reopen vs acquireHold → đúng một bên thắng, trạng thái nhất quán.
- I05 Batch upsert gửi lại 2 lần cùng reference → không nhân đôi.
- I06 10k record: batch insert < 3 s, `aggregateDaily` < 100 ms (đo, log kết quả trong CI – không fail cứng).
- I07 Event `VolumePeriodLocked` được ghi vào event registry trong cùng transaction.
- I08 403: KD gọi lock; Khai thác viên (không phải trưởng phòng) gọi reopen.
- I09 Import: file mẫu có 3 dòng lỗi → báo cáo đúng dòng/cột; import lại cùng file → `VOL_IMPORT_DUPLICATE_FILE`.

### 11.3 Tiêu chí nghiệm thu
- **AC-1 (FR-V01)** Given hợp đồng HĐ-001 Active và kỳ 10/2026 OPEN, When Khai thác nhập 3 dòng hợp lệ, Then tổng theo dịch vụ hiển thị đúng và audit ghi người nhập.
- **AC-2 (FR-V02)** Given kỳ có 2 dòng PENDING_RECONCILE, When bấm Khóa kỳ, Then 409 `VOL_PENDING_RECORDS`; sau khi confirm hết thì khóa thành công và Kế toán nhận thông báo realtime.
- **AC-3 (FR-V02)** Given kỳ LOCKED, When Khai thác viên sửa một dòng, Then 409 `VOL_PERIOD_LOCKED`.
- **AC-4 (PAY-05)** Given bảng thanh toán tháng 10 đã Submitted, When Trưởng Khai thác mở lại kỳ, Then 409 `VOL_PERIOD_HELD_BY_BILLING` kèm số bảng thanh toán.
- **AC-5 (lockSeq)** Given sheet Calculated trên kỳ lockSeq=1, kỳ bị mở lại rồi khóa lại (lockSeq=2), When Kế toán submit sheet, Then 409 `VOL_PERIOD_CHANGED_SINCE_CALC`, recalculate xong submit được.
- **AC-6 (FR-A03 phối hợp F05/F07)** Given giá lưu bãi đổi ngày 15/10, When Billing lấy `aggregateDaily`, Then tổng 01–14 và 15–31 tách đúng để nhân hai đơn giá.
- **AC-7 (FR-V03)** Given file 1.000 dòng có 5 dòng sai uom, When upload, Then batch FAILED với 5 lỗi chỉ đúng số dòng; không record nào được ghi.

---

## 12. Task breakdown

| ID | Mô tả | SP | Sprint | Người | Phụ thuộc |
|---|---|---|---|---|---|
| F06-T01 | Migration (period, record, hold, history, trigger) + entity + transitions + unit test | 3 | S3 | BE5 | F00 |
| F06-T02 | API tạo/xóa/xem kỳ, kiểm hợp đồng qua `ContractQuery` | 2 | S3 | BE5 | F04 `ContractQuery` |
| F06-T03 | Batch upsert record (JDBC batch, ON CONFLICT), sửa/xóa, confirm, validator uom | 3 | S3 | BE5 | F05 `ServiceCatalogQuery` |
| F06-T04 | Lock/reopen + lock_history + event + quyền | 3 | S3 | BE5 | F01 permission |
| F06-T05 | `VolumeQuery` (getLockedPeriod, aggregateDaily, sum, summary API) | 2 | S3 | BE5 | T03 |
| F06-T06 | `VolumePeriodGuard` (acquire/release hold, lockSeq) + test race I04 | 3 | S4 | BE5 (+BE6 tích hợp) | F07 submit |
| F06-T07 | Integration test I01–I08 + đo 10k record | 2 | S4 | BE5 | T01–T06 |
| F06-T08 | (COULD) Import CSV/XLSX hai pha + báo cáo lỗi + MinIO | 5 | S5 | BE5 | F00 MinIO |
| F06-T09 | `history()` cho AI anomaly | 1 | S5 | BE5 | F12 |

Tổng ≈ 24 SP (MUST ≈ 18 SP).

---

## 13. Rủi ro & lưu ý triển khai

| Rủi ro / lưu ý | Biện pháp |
|---|---|
| Đơn vị tính lệch catalog → tính tiền sai (lỗi hay gặp nhất, thiết kế 3.5) | Validator bắt buộc + uom catalog không đổi được khi đã dùng (F05) |
| Billing quên `releaseHold` → kỳ bị khóa vĩnh viễn | Integration test các chuyển tiếp Submitted→Revision/Rejected của F07; API admin xem holds trong `lock-history` |
| Bảng thanh toán tính trên số liệu cũ sau khi mở/khóa lại kỳ | `lockSeq` + `VOL_PERIOD_CHANGED_SINCE_CALC` |
| Load cả 10k record vào aggregate làm chậm/OOM | Record có repository riêng; bất biến giữ bằng khóa hàng period, không bằng collection |
| Trigger + domain kiểm 2 lần gây khó hiểu | Trigger chỉ là phòng thủ; thông báo lỗi người dùng đến từ domain; translator map `vol_period_locked` → `VOL_PERIOD_LOCKED` |
| Múi giờ: sản lượng ngày 31/10 23:30 giờ VN bị ghi thành 31/10 UTC hay 01/11 | `occurredOn` là `date` nghiệp vụ do nguồn cung cấp, không chuyển từ timestamp; import đọc cột ngày dạng `yyyy-MM-dd` |
| Định nghĩa kỳ (Q6) chưa chốt | Mặc định tháng dương lịch; API cho phép kỳ tùy ý nhưng không chồng |
| Import Excel lớn ngốn RAM | Apache POI streaming (`XSSF SAX`/`excel-streaming-reader`), giới hạn 20k dòng |
