# F11 – Scheduler (Bộ lập lịch & Job định kỳ)

> **Cập nhật:** 24/12/2026 · **Nền code hiện tại:** `.NET 10` (`PortFlow.Shared` `IScheduledJob` / `JobLockProvider` + các job từng phân hệ) + `React 19 / TypeScript` (`src/features/admin/scheduler`) · **Schema DB:** `shared.shedlock`
> Tham chiếu: [F03](F03-workflow-engine.md) · [F04](F04-contract-addendum.md) · [F05](F05-catalog-pricing.md) · [F08](F08-esign.md) · [F09](F09-notification.md)

> **Cập nhật triển khai thực tế (24/12/2026 — đồng bộ code .NET 10 & React 19):**
> - **Cơ chế khóa phân tán an toàn theo từng lượt chạy (`JobLockProvider`):** Cố định quyền sở hữu lock theo từng run (tránh giải phóng nhầm lock của tiến trình khác khi chạy worker song song) dùng chung bảng `shared.shedlock`.
> - **Các job định kỳ đã vận hành đầy đủ:**
>   - `ContractLifecycleJob` + nhắc hạn hợp đồng chống trùng (`V2026_12_16_0900__contract_reminder_dedup.sql`): tự kích hoạt `APPROVED → ACTIVE`, hết hạn `ACTIVE → EXPIRED`, gửi nhắc sắp hết hạn.
>   - `PriceListLifecycleJob`: tự chuyển `APPROVED → EFFECTIVE`, thay thế bản cũ (`SUPERSEDED`), hết hạn và gửi thông báo nhắc hạn bảng giá (`F09`).
>   - `SlaScanner` (`0 */5 * * * *`): quét bước duyệt quá hạn SLA và phát thông báo nhắc người duyệt (`F09`).
>   - `ESign` workers: gửi phiên ký (`PENDING_SEND`), retry backoff, poll dự phòng mỗi 15 phút, hết hạn phiên ký (TTL 7 ngày), phục hồi phiên kẹt `SENDING`.
>   - `KeycloakUserSyncJob`: đồng bộ danh bạ người dùng từ Keycloak.
> - **Màn hình Quản trị Job định kỳ (`/admin/scheduler`):** Cho phép `ADMIN` theo dõi lịch chạy, trạng thái lần chạy gần nhất và kích hoạt chạy tay phục vụ kiểm thử/vận hành.
> - *(Các mục chi tiết bên dưới giữ lại làm đặc tả kiến trúc & lịch trình gốc; lưu ý tên package Java trong tài liệu gốc tương ứng với .NET 10 `IScheduledJob`.)*

<!-- GLOSSARY:BEGIN -->
> 📖 **Chú thích mã ký hiệu.** `FR` = yêu cầu chức năng · `NFR` = yêu cầu phi chức năng · `CTR` = quy tắc Hợp đồng · `PRC` = quy tắc Bảng giá · `PAY` = quy tắc Bảng thanh toán · `APR` = quy tắc Phê duyệt · `QĐ` = quyết định thiết kế · `Q` = câu hỏi mở.

<details>
<summary>Các mã dùng trong file này (10)</summary>

| Mã | Ý nghĩa |
|---|---|
| `CTR-05` | Hệ thống tự chuyển Đã duyệt → Đang hiệu lực khi tới ngày, và → Hết hạn khi quá ngày. |
| `PRC-04` | Tạo phiên bản mới của bảng giá; khi bản mới có hiệu lực thì bản cũ chuyển "Bị thay thế". |
| `FR-A03` | Sau ngày hiệu lực của phụ lục thì nghiệp vụ dùng thông tin mới |
| `FR-K05` | Tự động chuyển Đang hiệu lực / Hết hạn |
| `FR-N01` | Thông báo: cần xử lý, bị từ chối, đã duyệt, ký xong, sắp hết hạn |
| `FR-W04` | Ủy quyền duyệt có thời hạn; nhắc quá hạn (SLA) |
| `NFR-09` | Quan sát – Có log, mã theo dõi xuyên suốt để dò lỗi |
| `NFR-10` | Chịu lỗi – Thông báo / ký điện tử lỗi không chặn nghiệp vụ chính |
| `QĐ-06` | Chống bấm 2 lần bằng Idempotency-Key, lưu cùng database với nghiệp vụ |
| `QĐ-09` | Kết quả ký nhận qua webhook là chính, hỏi định kỳ để dự phòng |

</details>
<!-- GLOSSARY:END -->




---

## 1. Tổng quan

### 1.1 Mục tiêu
Hiện thực actor hệ thống **Scheduler**: tự động chuyển trạng thái theo ngày (Approved→Active, Active→Expired, bảng giá Effective/Expired, phụ lục áp dụng), nhắc sắp hết hạn, và các job kỹ thuật (dọn idempotency, event publication, reconcile ký, SLA quá hạn).

**Nguyên tắc cốt lõi:** module `scheduler` **không chứa logic nghiệp vụ**. Nó chỉ (1) quyết định *khi nào* chạy, (2) lấy danh sách id đến hạn qua interface của module sở hữu, (3) gọi use case của module đó, mỗi item một transaction, (4) đo đạc & ghi log.

### 1.2 Yêu cầu đáp ứng

| Mã | Nội dung |
|---|---|
| FR-K05 / CTR-05 | Approved→Active khi đến ngày hiệu lực; Active→Expired khi hết hạn |
| PRC-04 / §1.7 bảng giá | Approved→Effective khi `valid_from` đến; Effective→Expired khi qua `valid_to` |
| FR-A03 | Phụ lục APPROVED có `effective_from ≤ today` được áp dụng |
| FR-N01 | Nhắc HĐ/bảng giá sắp hết hạn (30/15/7 ngày), không nhắc lặp |
| FR-W04 (COULD) | Phát hiện bước workflow quá SLA (job gọi F03) |
| QĐ-09 | Reconcile phiên ký InProgress quá 1h (job gọi F08) |
| QĐ-06 | Dọn bảng idempotency sau 48h |
| NFR-09 | Metrics/log cho mỗi lần chạy job |
| NFR-10 | Một item lỗi không chặn cả batch, không chặn API |

### 1.3 Ngoài phạm vi
- Lịch động do người dùng tự đặt (cron UI). Lịch cố định trong cấu hình.
- Lập bảng thanh toán tự động cuối kỳ (Kế toán chủ động lập – F07).

---

## 2. Phụ thuộc

| Hướng | Module | Interface |
|---|---|---|
| Cần | F00 | `BusinessClock`, profile `worker`, metrics (Micrometer), correlation-id |
| Cần | F04 | `ContractLifecycleService` (activate/expire/applyAddendum/findExpiringOn) |
| Cần | F05 | `PriceListLifecycleService` (makeEffective/expire/findExpiringOn) |
| Cần | F03 | `WorkflowSlaService.findOverdueSteps/markOverdue` (S5, COULD) |
| Cần | F08 | `SigningReconciliationService.findStale/reconcile` (S5) |
| Cần | F00 | `IdempotencyStore.purgeOlderThan`, Spring Modulith `CompletedEventPublications.deletePublicationsOlderThan` |
| Cung cấp | F09 (gián tiếp) | Các use case được gọi tự phát event `ContractExpiringSoon`, `PriceListExpiringSoon`, `ContractActivated`… |
| Cung cấp | Admin/Demo | `POST /admin/jobs/{name}/run`, `GET /admin/jobs`, time-travel clock (dev) |

```mermaid
flowchart LR
    CLK[BusinessClock<br/>Asia/Ho_Chi_Minh] --> SCH[F11 Scheduler<br/>profile worker + ShedLock]
    SCH -- ContractLifecycleService --> CON[F04 Contract]
    SCH -- PriceListLifecycleService --> PRC[F05 Pricing]
    SCH -- WorkflowSlaService --> WF[F03 Workflow]
    SCH -- SigningReconciliationService --> SIG[F08 E-Sign]
    SCH -- IdempotencyStore / EventPublications --> SH[F00 shared]
    CON & PRC & WF -. events .-> NOTI[F09 Notification]
    CON & PRC -. events .-> AUD[F10 Audit]
```

---

## 3. Thiết kế

### 3.1 Quyết định: ShedLock + `@Scheduled` thay vì Quartz

| Tiêu chí | Quartz (JDBC store) | **ShedLock + @Scheduled (chọn)** |
|---|---|---|
| Khóa phân tán khi scale worker | Có | Có (bảng `shared.shedlock`) |
| Số bảng | 11 bảng `QRTZ_*` | 1 bảng |
| Lịch động / misfire policy | Mạnh | Không cần – job tự "đuổi kịp" bằng truy vấn `≤ today` |
| Độ phức tạp học & test | Cao | Thấp |
| Tương thích Boot 4 | starter có | ShedLock 6.x – BE1 kiểm tra BOM S1 |

**Vì sao:** mọi job đều là *idempotent catch-up query* ("tìm mọi bản ghi đến hạn ≤ hôm nay"), nên không cần misfire/persisted trigger của Quartz. Nếu worker chết 3 ngày, lần chạy kế tiếp tự xử lý hết phần tồn.

### 3.2 Class diagram

```mermaid
classDiagram
    class ScheduledJob {
        <<interface>>
        +String name()
        +JobResult run(JobContext ctx)
    }
    class JobContext {
        +LocalDate today
        +Instant now
        +String correlationId
        +boolean manual
        +UUID triggeredBy
    }
    class JobResult {
        +int processed
        +int succeeded
        +int failed
        +List~String~ errors
        +Duration duration
    }
    class JobRunner {
        <<component>>
        +JobResult execute(ScheduledJob job, boolean manual, UUID actor)
        -recordRun(name, result)
        -metrics
    }
    class BatchProcessor {
        <<component>>
        +JobResult forEach(List~UUID~ ids, Consumer~UUID~ action)
    }
    class JobTriggers {
        <<@Profile worker>>
        @Scheduled + @SchedulerLock cho từng job
    }
    class JobRegistry {
        +Map~String,ScheduledJob~ jobs
        +find(name)
    }
    class ContractActivationJob
    class ContractExpiryJob
    class AddendumEffectiveJob
    class PriceListEffectiveJob
    class PriceListExpiryJob
    class ExpiringSoonReminderJob
    class WorkflowSlaJob
    class SigningReconcileJob
    class IdempotencyCleanupJob
    class EventPublicationCleanupJob
    class ReminderLog {
        <<repository>>
        +boolean tryMark(entityType, entityId, threshold, targetDate)
    }

    ScheduledJob <|.. ContractActivationJob
    ScheduledJob <|.. ContractExpiryJob
    ScheduledJob <|.. AddendumEffectiveJob
    ScheduledJob <|.. PriceListEffectiveJob
    ScheduledJob <|.. PriceListExpiryJob
    ScheduledJob <|.. ExpiringSoonReminderJob
    ScheduledJob <|.. WorkflowSlaJob
    ScheduledJob <|.. SigningReconcileJob
    ScheduledJob <|.. IdempotencyCleanupJob
    ScheduledJob <|.. EventPublicationCleanupJob
    JobTriggers --> JobRunner
    JobRunner --> JobRegistry
    JobRunner --> ScheduledJob
    ContractActivationJob --> BatchProcessor
    ExpiringSoonReminderJob --> ReminderLog
```

### 3.3 Danh mục job

| Job | Lịch (cron, zone Asia/Ho_Chi_Minh) | lockAtMostFor | Gọi | Sprint |
|---|---|---|---|---|
| `contract-activation` | `0 5 * * * *` (mỗi giờ phút 05) | 30m | `ContractLifecycleService.findDueForActivation` → `activate(id)` | S3 |
| `contract-expiry` | `0 10 0 * * *` (00:10 hằng ngày) + mỗi giờ để đuổi kịp | 30m | `findDueForExpiry` → `expire(id)` | S3 |
| `addendum-effective` | `0 7 * * * *` | 30m | `findDueAddenda` → `applyAddendum(id)` | S3 |
| `pricelist-effective` | `0 15 0 * * *` + mỗi giờ | 30m | `PriceListLifecycleService.findDueForEffective` → `makeEffective(id)` (tự supersede version cũ – PRC-04) | S3 |
| `pricelist-expiry` | `0 20 0 * * *` | 30m | `findDueForExpiry` → `expire(id)` | S3 |
| `expiring-soon-reminder` | `0 0 8 * * *` (08:00) | 1h | F04/F05 `findExpiringOn(today+N)` với N ∈ {30,15,7} → `ReminderLog.tryMark` → `publishExpiringSoon` | S3 |
| `workflow-sla` (COULD) | `0 */15 * * * *` | 10m | `WorkflowSlaService.findOverdueSteps(now)` → `markOverdue(stepId)` (F03 phát `StepOverdue`) | S5 |
| `esign-reconcile` | `0 */15 * * * *` | 10m | `SigningReconciliationService.findStale(now − 1h)` → `reconcile(id)` (QĐ-09) | S5 |
| `idempotency-cleanup` | `0 30 2 * * *` | 1h | `IdempotencyStore.purgeOlderThan(now − 48h)` | S4 |
| `event-publication-cleanup` | `0 45 2 * * *` | 1h | xóa `event_publication` đã completed > 7 ngày; cảnh báo nếu incomplete > 1h | S4 |
| `reminder-log-cleanup` | `0 0 3 1 * *` | 1h | xóa `reminder_sent` > 180 ngày | S5 |

> Các job chuyển trạng thái chạy **mỗi giờ** chứ không chỉ nửa đêm: (1) đuổi kịp nếu worker vừa khởi động lại, (2) HĐ được duyệt lúc 10h với `effective_from = hôm nay` nhưng cần ký → ký xong lúc 15h sẽ được kích hoạt trong ≤ 1h (ngoài đường kích hoạt ngay trong `onSigned`).

### 3.4 Ngữ nghĩa thời gian & đuổi kịp (catch-up)

- `BusinessClock.today()` = `LocalDate.now(Clock, ZoneId.of("Asia/Ho_Chi_Minh"))`. Mọi so sánh ngày nghiệp vụ dùng giá trị này; cron cũng khai báo `zone = "Asia/Ho_Chi_Minh"`.
- Truy vấn luôn là `≤ today` / `< today`, **không** `= today` → worker chết N ngày vẫn xử lý đủ.
- Nhắc hạn: thay vì `= today+30`, dùng *ngưỡng đã vượt*: chọn HĐ có `effective_to − today ≤ N` và chưa có `reminder_sent(entity, N)`; nếu worker chết qua mốc 30 → lần chạy sau vẫn gửi nhắc 30 (một lần) rồi tới 15… Không gửi ngưỡng lớn hơn khi đã qua ngưỡng nhỏ hơn (ví dụ còn 5 ngày → chỉ gửi mốc 7, đánh dấu luôn 30 và 15 là `SKIPPED`).
- Thứ tự trong cùng ngày: `addendum-effective` (phút 07) chạy sau `contract-activation` (phút 05) nhưng trước `contract-expiry` lần chạy giờ kế tiếp; `ContractLifecycleService.expire` **kiểm tra lại** có phụ lục EXTENSION APPROVED đến hạn hay không trước khi expire (tránh expire rồi lại active).

### 3.5 Không có máy trạng thái riêng
Scheduler không sở hữu aggregate. Trạng thái một lần chạy được lưu ở `shared.job_run` để tra cứu/demo.

---

## 4. Mô hình dữ liệu

```mermaid
erDiagram
    SHEDLOCK {
        varchar name PK
        timestamptz lock_until
        timestamptz locked_at
        varchar locked_by
    }
    JOB_RUN {
        bigint id PK
        text job_name
        timestamptz started_at
        timestamptz finished_at
        date business_date
        boolean manual
        uuid triggered_by
        int processed
        int succeeded
        int failed
        jsonb errors
        text correlation_id
    }
    REMINDER_SENT {
        text entity_type PK
        uuid entity_id PK
        int threshold_days PK
        date target_date PK
        text outcome
        timestamptz sent_at
    }
```

**File:** `V2026_11_16_1000__scheduler_init.sql`

```sql
CREATE SCHEMA IF NOT EXISTS scheduler;

-- ShedLock (schema shared để F08/F03 cũng dùng nếu cần)
CREATE TABLE IF NOT EXISTS shared.shedlock (
    name        varchar(64)  NOT NULL PRIMARY KEY,
    lock_until  timestamptz  NOT NULL,
    locked_at   timestamptz  NOT NULL,
    locked_by   varchar(255) NOT NULL
);

CREATE TABLE scheduler.job_run (
    id              bigserial PRIMARY KEY,
    job_name        text        NOT NULL,
    started_at      timestamptz NOT NULL,
    finished_at     timestamptz,
    business_date   date        NOT NULL,
    manual          boolean     NOT NULL DEFAULT false,
    triggered_by    uuid,
    processed       int         NOT NULL DEFAULT 0,
    succeeded       int         NOT NULL DEFAULT 0,
    failed          int         NOT NULL DEFAULT 0,
    errors          jsonb       NOT NULL DEFAULT '[]'::jsonb,   -- [{id, errorCode, message}] tối đa 50
    correlation_id  text        NOT NULL,
    CONSTRAINT ck_job_run_counts CHECK (processed = succeeded + failed)
);
CREATE INDEX ix_job_run_name_time ON scheduler.job_run (job_name, started_at DESC);

-- Chống nhắc lặp (FR-N01 / §3.7 thiết kế gốc)
CREATE TABLE scheduler.reminder_sent (
    entity_type     text        NOT NULL,      -- 'CONTRACT' | 'PRICE_LIST'
    entity_id       uuid        NOT NULL,
    threshold_days  int         NOT NULL,      -- 30 | 15 | 7
    target_date     date        NOT NULL,      -- effective_to/valid_to tại thời điểm nhắc
    outcome         text        NOT NULL,      -- 'SENT' | 'SKIPPED'
    sent_at         timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (entity_type, entity_id, threshold_days, target_date),
    CONSTRAINT ck_reminder_threshold CHECK (threshold_days > 0),
    CONSTRAINT ck_reminder_outcome   CHECK (outcome IN ('SENT','SKIPPED'))
);
```

> `target_date` nằm trong khóa: nếu HĐ được gia hạn (effective_to đổi), chu kỳ nhắc mới bắt đầu lại cho ngày hết hạn mới.

`ReminderLog.tryMark` = `INSERT ... ON CONFLICT DO NOTHING RETURNING 1` → chỉ người chèn thành công mới phát event (idempotent kể cả khi job chạy lại).

---

## 5. API (Admin / Demo)

| Method | Path | Permission | Idem-Key | Mô tả |
|---|---|---|---|---|
| GET | `/api/v1/admin/jobs` | `System.Jobs` | – | Danh sách job, cron, lần chạy gần nhất, trạng thái lock |
| GET | `/api/v1/admin/jobs/{name}/runs?page=&size=` | `System.Jobs` | – | Lịch sử chạy (`job_run`) |
| POST | `/api/v1/admin/jobs/{name}/run` | `System.Jobs` | ✔ | Chạy ngay (vẫn qua ShedLock; nếu đang chạy → 409) |
| GET | `/api/v1/admin/clock` | `System.Jobs` | – | Ngày nghiệp vụ hiện tại + offset |
| PUT | `/api/v1/admin/clock` | `System.Jobs` | – | **Chỉ profile `dev`/`demo`**: đặt offset "du hành thời gian" |
| DELETE | `/api/v1/admin/clock` | `System.Jobs` | – | Về thời gian thật |

> Endpoint admin nằm ở API host nhưng việc thực thi `run` được gửi sang worker? Để đơn giản: **API host cũng có thể chạy job khi gọi thủ công** (JobRunner là bean chung, không phụ thuộc profile; chỉ `JobTriggers` (`@Scheduled`) mới `@Profile("worker")`). ShedLock đảm bảo không chạy trùng với worker.

`POST /api/v1/admin/jobs/contract-activation/run` → `200`
```json
{ "job": "contract-activation", "businessDate": "2027-01-01", "manual": true,
  "processed": 3, "succeeded": 2, "failed": 1,
  "errors": [ { "id": "0192...c09", "errorCode": "CTR_INVALID_STATE", "message": "Contract đã ở trạng thái CANCELLED" } ],
  "durationMs": 184, "correlationId": "job-8f2a..." }
```

`PUT /api/v1/admin/clock` (dev/demo)
```json
{ "businessDate": "2027-01-01" }
```
→ `{ "realDate": "2026-12-10", "businessDate": "2027-01-01", "offsetDays": 22 }`

### Mã lỗi

| Code | HTTP | Khi nào |
|---|---|---|
| `SYS_JOB_NOT_FOUND` | 404 | Tên job không tồn tại |
| `SYS_JOB_RUNNING` | 409 | Job đang giữ lock |
| `SYS_JOB_DISABLED` | 409 | Job tắt qua `portflow.jobs.<name>.enabled=false` |
| `SYS_CLOCK_NOT_ADJUSTABLE` | 403 | Gọi PUT clock ngoài profile dev/demo |
| `SYS_CLOCK_BACKWARD` | 422 | Đặt ngày nhỏ hơn ngày nghiệp vụ hiện tại (tránh dữ liệu đi ngược thời gian) |

---

## 6. Luồng xử lý

### 6.1 Chạy định kỳ với ShedLock và xử lý từng item

```mermaid
sequenceDiagram
    participant T as JobTriggers (@Scheduled, worker-1)
    participant T2 as JobTriggers (worker-2)
    participant L as ShedLock (shared.shedlock)
    participant R as JobRunner
    participant J as ContractActivationJob
    participant CS as ContractLifecycleService (F04)
    participant DB as PostgreSQL
    T->>L: lock("contract-activation", atMost 30m)
    T2->>L: lock("contract-activation")
    L-->>T2: đã bị giữ → bỏ qua lượt này
    L-->>T: OK
    T->>R: execute(job)
    R->>DB: INSERT job_run(started)
    R->>J: run(ctx{today, correlationId})
    J->>CS: findDueForActivation(today, limit 500)
    CS-->>J: [c1, c2, c3]
    loop mỗi id (BatchProcessor)
        J->>CS: activate(id, today) [REQUIRES_NEW tx]
        alt thành công
            CS->>DB: UPDATE contract ACTIVE · audit · event ContractActivated · COMMIT
        else DomainException / lỗi
            CS-->>J: exception → ghi errors[], tiếp tục item sau
        end
    end
    J-->>R: JobResult(3,2,1)
    R->>DB: UPDATE job_run(finished, counts)
    R->>R: metrics portflow.job.items{job,result}
    T->>L: unlock
```

### 6.2 Nhắc sắp hết hạn (30/15/7) không lặp

```mermaid
sequenceDiagram
    participant J as ExpiringSoonReminderJob
    participant CS as ContractLifecycleService
    participant RL as ReminderLog
    participant EV as Event registry
    participant N as Notification (F09)
    J->>CS: findExpiringWithin(today, 30)  (effective_to − today ≤ 30, ACTIVE)
    CS-->>J: [(c1, effTo=+28), (c2, effTo=+5)]
    J->>J: c1 → ngưỡng phù hợp = 30; c2 → ngưỡng = 7 (30,15 đánh SKIPPED)
    J->>RL: tryMark(CONTRACT, c1, 30, effTo) → inserted
    J->>CS: publishExpiringSoon(c1, daysLeft=28)
    CS->>EV: ContractExpiringSoon
    EV-->>N: tạo thông báo cho owner + trưởng phòng KD
    J->>RL: tryMark(CONTRACT, c2, 7, effTo) → inserted
    J->>CS: publishExpiringSoon(c2, daysLeft=5)
    Note over J,RL: Chạy lại cùng ngày: tryMark trả conflict → không phát lại
```

### 6.3 Đuổi kịp sau khi worker chết 3 ngày

```mermaid
sequenceDiagram
    participant W as Worker (khởi động lại 04/01)
    participant J1 as ContractActivationJob
    participant J2 as ContractExpiryJob
    participant DB as PostgreSQL
    Note over DB: HĐ A: APPROVED, from=02/01 · HĐ B: ACTIVE, to=31/12
    W->>J1: run(today=04/01)
    J1->>DB: APPROVED AND effective_from ≤ 04/01 → A
    J1->>DB: A → ACTIVE (activated_at = now, event ghi effectiveFrom=02/01)
    W->>J2: run(today=04/01)
    J2->>DB: ACTIVE AND effective_to < 04/01 → B
    J2->>DB: kiểm tra phụ lục EXTENSION APPROVED đến hạn của B? không → EXPIRED
```

### 6.4 Demo bằng time-travel clock

```mermaid
sequenceDiagram
    actor ADM as Admin (demo)
    participant API as AdminJobController
    participant CLK as AdjustableBusinessClock (@Profile dev,demo)
    participant R as JobRunner
    ADM->>API: PUT /admin/clock {businessDate: 2027-01-01}
    API->>CLK: setOffset(+22 ngày)
    ADM->>API: POST /admin/jobs/contract-activation/run
    API->>R: execute(manual=true, actor)
    R-->>ADM: processed=1, HĐ HD-2027-0001 ACTIVE
    ADM->>API: DELETE /admin/clock
```

---

## 7. Sự kiện

Scheduler **không tự định nghĩa event nghiệp vụ**; event được phát bởi use case của module sở hữu khi job gọi:

| Event | Phát bởi (khi job gọi) | Payload |
|---|---|---|
| `ContractActivated` | F04 `activate` | contractId, number, reason=`SCHEDULE` |
| `ContractExpired` | F04 `expire` | contractId, effectiveTo |
| `ContractExpiringSoon` | F04 `publishExpiringSoon` | contractId, number, customerId, effectiveTo, daysLeft, thresholdDays |
| `AddendumEffective` | F04 `applyAddendum` | §F04-7 |
| `PriceListEffective` / `PriceListSuperseded` / `PriceListExpired` | F05 | priceListId, version, scope |
| `PriceListExpiringSoon` | F05 | priceListId, validTo, daysLeft |
| `StepOverdue` (COULD) | F03 | instanceId, stepId, assigneeIds, dueAt |
| `JobRunFailed` (kỹ thuật) | F11 | jobName, failed, correlationId → F09 gửi Admin khi `failed > 0` |

Consumed: không.

---

## 8. Business rules & validation

| Rule | Mô tả | Nơi thực thi | Test |
|---|---|---|---|
| SCH-R1 | Không logic nghiệp vụ trong scheduler; guard trạng thái nằm ở use case module | Code review + ArchUnit (`scheduler` chỉ import `*.api`) | ArchUnit |
| SCH-R2 | Mỗi item một transaction (`REQUIRES_NEW`); lỗi 1 item không rollback item khác | `BatchProcessor` | IT: 3 HĐ, 1 bị hủy giữa chừng → 2 thành công |
| SCH-R3 | Idempotent: chạy 2 lần liên tiếp không đổi kết quả | Query `≤ today` + guard trạng thái + `reminder_sent` | IT chạy 2 lần |
| SCH-R4 | Không chạy trùng giữa nhiều worker | ShedLock `lockAtLeastFor=30s` | IT 2 thread cùng trigger |
| SCH-R5 | Ngày nghiệp vụ theo Asia/Ho_Chi_Minh | `BusinessClock` | Unit: 23:30 UTC 31/12 = 06:30 01/01 VN |
| SCH-R6 | Catch-up: dùng `≤ today` | Query module | IT worker chết 3 ngày (clock offset) |
| SCH-R7 | Expire kiểm tra phụ lục gia hạn đến hạn trước | F04 `expire` | IT |
| SCH-R8 | Nhắc: một lần mỗi (entity, ngưỡng, target_date); không nhắc ngưỡng lớn khi đã qua ngưỡng nhỏ | `ReminderThresholdPolicy` + PK | Unit + IT |
| SCH-R9 | Batch giới hạn `limit` (mặc định 500); còn tồn → vòng lặp tiếp cho đến hết hoặc hết `lockAtMostFor` | `BatchProcessor` | IT 1.200 bản ghi |
| SCH-R10 | Time-travel chỉ ở profile `dev`/`demo`; không lùi ngày | `AdjustableBusinessClock` | IT profile prod → 403 |

Cấu hình:
```yaml
portflow:
  business-zone: Asia/Ho_Chi_Minh
  jobs:
    contract-activation:  { enabled: true, cron: "0 5 * * * *",  batch-size: 500 }
    expiring-soon-reminder: { enabled: true, cron: "0 0 8 * * *", thresholds: [30, 15, 7] }
    idempotency-cleanup:  { enabled: true, retention: 48h }
    event-publication-cleanup: { enabled: true, retention: 7d, incomplete-alert-after: 1h }
```

---

## 9. Đồng thời, bảo mật, hiệu năng

- **Job vs người dùng:** use case module lấy item bằng `SELECT ... FOR UPDATE SKIP LOCKED` hoặc dựa `@Version`; nếu người dùng vừa hủy HĐ → guard trạng thái ném `CTR_INVALID_STATE` → ghi `errors`, không retry.
- **Job vs job:** ShedLock theo tên; các job khác tên có thể chạy song song vì đụng bảng khác hoặc trạng thái khác.
- **Bảo mật:** job chạy với `SystemActor` (`actorId = 00000000-0000-0000-0000-000000000001`, tên "Hệ thống") – F10 audit ghi rõ actor hệ thống; endpoint admin cần `System.Jobs` (chỉ Admin). Admin chạy thủ công → audit ghi `triggeredBy`.
- **Correlation:** mỗi lần chạy sinh `correlationId = "job-" + UUID`, đặt vào MDC → event → consumer (NFR-09).
- **Hiệu năng:** dùng partial index (`WHERE status='APPROVED'`, `'ACTIVE'`) do F04/F05 tạo; `findDue*` trả id thôi. Metrics: `portflow.job.duration{job}`, `portflow.job.items{job,result}`, `portflow.job.last_success{job}` (gauge timestamp) – alert nếu `last_success` của job ngày > 26h.

---

## 10. Cấu trúc package

```
com.portflow.scheduler
├── api/            (rỗng – module khác không gọi scheduler)
├── application/
│   ├── ScheduledJob.java, JobContext.java, JobResult.java
│   ├── JobRunner.java, BatchProcessor.java, JobRegistry.java
│   ├── ReminderThresholdPolicy.java
│   └── jobs/ ContractActivationJob, ContractExpiryJob, AddendumEffectiveJob,
│             PriceListEffectiveJob, PriceListExpiryJob, ExpiringSoonReminderJob,
│             WorkflowSlaJob, SigningReconcileJob, IdempotencyCleanupJob, EventPublicationCleanupJob
├── infrastructure/
│   ├── JobTriggers.java            (@Profile("worker"), @Scheduled + @SchedulerLock)
│   ├── ShedLockConfig.java         (@EnableSchedulerLock, JdbcTemplateLockProvider usingDbTime())
│   ├── JobRunRepository.java, ReminderLogJdbc.java
│   └── AdjustableBusinessClock.java (@Profile({"dev","demo"}) @Primary)
└── web/
    └── AdminJobController.java, AdminClockController.java
```

```java
public interface ScheduledJob {
    String name();
    JobResult run(JobContext ctx);
}

@Component
@RequiredArgsConstructor
class ContractActivationJob implements ScheduledJob {
    private final ContractLifecycleService contracts;   // com.portflow.contract.api
    private final BatchProcessor batch;
    public String name() { return "contract-activation"; }
    public JobResult run(JobContext ctx) {
        return batch.drain(
            () -> contracts.findDueForActivation(ctx.today(), ctx.batchSize()),
            id -> contracts.activate(id, ctx.today()));
    }
}

@Component
class BatchProcessor {
    private final TransactionTemplate requiresNew;     // PROPAGATION_REQUIRES_NEW
    /** Lặp lấy lô id cho tới khi rỗng hoặc hết thời gian; mỗi id một transaction; id lỗi bị loại khỏi lô sau. */
    JobResult drain(Supplier<List<UUID>> fetch, Consumer<UUID> action) { /* ... */ }
}

@Component @Profile("worker")
class JobTriggers {
    @Scheduled(cron = "${portflow.jobs.contract-activation.cron}", zone = "${portflow.business-zone}")
    @SchedulerLock(name = "contract-activation", lockAtMostFor = "PT30M", lockAtLeastFor = "PT30S")
    void contractActivation() { runner.execute(registry.find("contract-activation"), false, null); }
    // ... tương tự cho các job khác
}

// F00 cung cấp BusinessClock; dev/demo thay bằng bản có offset
@Component @Profile({"dev","demo"}) @Primary
class AdjustableBusinessClock implements BusinessClock {
    private final AtomicLong offsetDays = new AtomicLong();
    public LocalDate today() { return LocalDate.now(ZONE).plusDays(offsetDays.get()); }
    public Instant now() { return Instant.now().plus(Duration.ofDays(offsetDays.get())); }
}
```

> Lưu ý `drain`: nếu một id lỗi lặp lại mãi ở lô đầu (ví dụ dữ liệu hỏng), `BatchProcessor` giữ `Set<UUID> failed` trong lần chạy và truyền vào `fetch` dạng `excludeIds` để không vòng lặp vô hạn.

---

## 11. Test plan & tiêu chí nghiệm thu

**Unit:** `ReminderThresholdPolicyTest` (còn 28 → 30; còn 14 → 15 + SKIPPED 30; còn 5 → 7 + SKIPPED 30,15; còn 0/−1 → không nhắc), `BusinessClockTest` (đổi ngày theo múi giờ), `BatchProcessorTest` (lỗi giữa lô, exclude, giới hạn thời gian).

**Integration (Testcontainers, `AdjustableBusinessClock`):**
- Activation/expiry/addendum/pricelist với dữ liệu seed; chạy 2 lần → idempotent.
- 2 `JobRunner` song song cùng job → chỉ 1 ghi `job_run`.
- 1 item ném exception → các item khác vẫn commit, `job_run.failed=1`.
- Catch-up: offset +3 ngày → xử lý đủ.
- Endpoint admin: 403 không có `System.Jobs`; PUT clock ở profile `prod` → 403.

| # | Given | When | Then |
|---|---|---|---|
| AC1 | HĐ APPROVED `effective_from` = hôm nay, không cần ký | job `contract-activation` chạy | HĐ ACTIVE, audit actor "Hệ thống", thông báo cho KD |
| AC2 | HĐ ACTIVE `effective_to` = hôm qua | job `contract-expiry` | HĐ EXPIRED |
| AC3 | HĐ ACTIVE còn 30 ngày | job nhắc chạy 2 lần trong ngày | Đúng 1 thông báo, 1 dòng `reminder_sent` |
| AC4 | Worker tắt 3 ngày, có 2 HĐ đến hạn trong thời gian đó | Worker bật lại | Cả 2 được xử lý ở lần chạy đầu |
| AC5 | 2 worker chạy | Đến giờ cron | Job chỉ chạy trên 1 worker (ShedLock) |
| AC6 | Profile demo | Admin đặt ngày 01/01/2027 rồi chạy job | HĐ hiệu lực 01/01/2027 chuyển ACTIVE |
| AC7 | Bảng giá v2 APPROVED `valid_from` = hôm nay, v1 EFFECTIVE | job `pricelist-effective` | v2 EFFECTIVE, v1 SUPERSEDED `valid_to` = hôm qua (PRC-04) |

---

## 12. Task breakdown

| ID | Mô tả | SP | Sprint | Người | Phụ thuộc |
|---|---|---|---|---|---|
| F11-T01 | Khung: `ScheduledJob`, `JobRunner`, `BatchProcessor`, `job_run`, ShedLock config, profile worker | 3 | S3 | BE4 (review BE1) | F00 worker profile |
| F11-T02 | Job contract-activation / contract-expiry / addendum-effective | 2 | S3 | BE4 | F04-T09, T11 |
| F11-T03 | Job pricelist-effective / pricelist-expiry | 1 | S3 | BE4 | F05 `PriceListLifecycleService` |
| F11-T04 | Expiring-soon reminder + `reminder_sent` + policy | 2 | S3 | BE4 | F09 |
| F11-T05 | Admin API (list/run/runs) + `AdjustableBusinessClock` | 2 | S3 | BE4 | F01 permission |
| F11-T06 | Cleanup jobs (idempotency, event publication) | 1 | S4 | BE4 | F00 |
| F11-T07 | Hook job esign-reconcile & workflow-sla (gọi interface F08/F03) | 1 | S5 | BE4 | F08, F03 |
| F11-T08 | Metrics + alert `last_success`, `JobRunFailed` → Admin | 1 | S5 | BE4 | F00 metrics |
| F11-T09 | IT: idempotent, catch-up, ShedLock song song, lỗi từng item | 2 | S3–S4 | BE4 | – |

**Tổng:** 15 SP (S3: 10, S4: 2, S5: 3 – bao gồm 1 SP test trải S4).

---

## 13. Rủi ro & lưu ý triển khai

- **Lệch múi giờ** là lỗi kinh điển (Active sớm/muộn 1 ngày). Cấm `LocalDate.now()` không tham số trong toàn repo (ArchUnit/Checkstyle), container đặt `TZ=UTC`, nghiệp vụ dùng `BusinessClock`.
- **`@Scheduled` mặc định chạy đơn luồng** – một job treo chặn job khác. Cấu hình `spring.task.scheduling.pool.size=4` và `lockAtMostFor` hợp lý; job dài (reconcile ký gọi HTTP) đặt timeout HTTP.
- **Spring Modulith event registry** đã có job republish incomplete events riêng (cấu hình `spring.modulith.events.republish-outstanding-events-on-restart=true`); `event-publication-cleanup` chỉ dọn completed – thống nhất với BE1.
- Kiểm tra bản ShedLock tương thích Spring Boot 4 / Spring Framework 7 trong spike S1 (Master §8). Phương án B: tự viết lock bằng `pg_try_advisory_lock(hashtext(name))`.
- Time-travel clock tiện demo nhưng **nguy hiểm**: chỉ bật profile demo, không cho lùi ngày, hiển thị banner "Ngày nghiệp vụ giả lập" qua `/me` để FE cảnh báo.
- Ghi `activated_at = now()` (thời điểm thật) nhưng event mang `effectiveFrom` để thông báo đúng ngữ nghĩa khi đuổi kịp.
