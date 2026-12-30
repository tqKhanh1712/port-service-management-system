# F10 – Audit log & Truy vết (Nhật ký kiểm toán & Chuỗi băm SHA-256)

> **Cập nhật:** 24/12/2026 · **Nền code hiện tại:** `.NET 10` (`PortFlow.Audit`) + `React 19 / TypeScript` (`src/features/audit`) · **Schema DB:** `audit`
> Liên kết: [F01](F01-identity-authz.md) · [F03](F03-workflow-engine.md) · [F06](F06-volume.md) · [F07](F07-billing.md) · [F08](F08-esign.md)

> **Cập nhật triển khai thực tế (24/12/2026 — đồng bộ code .NET 10 & React 19):**
> - **Phân cấp xem Audit chặt chẽ theo Vai trò & Phòng ban (`AuditController.cs` + `AuditSearchPage.tsx`):**
>   - **Nhân viên nghiệp vụ (`SALES`, `OPERATIONS`, `ACCOUNTANT`):** Không có quyền truy cập trang tra cứu Audit chung.
>   - **Trưởng phòng Kinh doanh (`SALES_MANAGER`):** Chỉ xem nhật ký trong phạm vi phòng Kinh doanh: `CUSTOMER`, `CONTRACT`, `ADDENDUM`, `PRICE_LIST`, `SERVICE_GROUP`, `SERVICE`, `WORKFLOW_INSTANCE`, `WORKFLOW_STEP`, `SIGNING_SESSION`.
>   - **Pháp chế (`LEGAL`):** Chỉ xem nhật ký phạm vi pháp lý: `CUSTOMER`, `CONTRACT`, `ADDENDUM`, `WORKFLOW_INSTANCE`, `WORKFLOW_STEP`, `SIGNING_SESSION`.
>   - **Trưởng phòng Khai thác (`OPERATIONS_LEAD`):** Chỉ xem nhật ký phạm vi Khai thác: `VOLUME_PERIOD`, `VOLUME_RECORD`, `VOLUME_IMPORT`, `CONTRACT` (đã cấp `Audit.Read` qua `V2026_12_16_0930__grant_operations_audit_read.sql`).
>   - **Kế toán trưởng (`CHIEF_ACCOUNTANT`):** Chỉ xem nhật ký phạm vi Kế toán: `PAYMENT_SHEET`, `BILLING_HOLD`, `VOLUME_PERIOD`, `WORKFLOW_INSTANCE`, `WORKFLOW_STEP`, `SIGNING_SESSION` (đã cấp `Audit.Read` qua `V2026_12_14_1100__grant_billing_audit_read.sql`).
>   - **Ban Giám đốc (`DIRECTOR`):** Xem toàn bộ nhật ký nghiệp vụ toàn công ty, **tự động loại trừ** nhóm log kỹ thuật IT (`AdminOnlyEntityTypes`: `USER`, `HTTP_REQUEST`, `AuditExport`, `AUDIT_QUERY`).
>   - **Quản trị (`ADMIN`):** Xem toàn bộ nhật ký hệ thống + vận hành tính năng **Kiểm tra toàn vẹn chuỗi băm SHA-256** (`Verify Hash Chain`).
> - **Đồng bộ bộ lọc Frontend & Việt hóa 100% (`auditLabels.ts`, `AuditSearchPage.tsx`):** Dropdown `Loại hồ sơ` và `Hành động` tự động lọc theo đúng phạm vi vai trò đang đăng nhập; toàn bộ nhãn hành động, loại đối tượng và trạng thái được Việt hóa hoàn toàn.
> - **Chống trùng sự kiện & Bất biến:** Bổ sung index chống trùng sự kiện (`V2026_12_14_0900__audit_event_dedup_index.sql`); bảng `audit.audit_entry` append-only bất biến, mọi chỉnh sửa trực tiếp trong DB đều bị công cụ Verify phát hiện chính xác ID bị phá vỡ chuỗi băm SHA-256.
> - *(Các mục chi tiết bên dưới giữ lại làm đặc tả kiến trúc & thiết kế gốc; lưu ý tên package Java trong tài liệu gốc tương ứng với `PortFlow.Audit` trên .NET 10.)*

<!-- GLOSSARY:BEGIN -->
> 📖 **Chú thích mã ký hiệu.** `FR` = yêu cầu chức năng · `NFR` = yêu cầu phi chức năng · `CTR` = quy tắc Hợp đồng · `PRC` = quy tắc Bảng giá · `PAY` = quy tắc Bảng thanh toán · `APR` = quy tắc Phê duyệt · `QĐ` = quyết định thiết kế · `Q` = câu hỏi mở.

<details>
<summary>Các mã dùng trong file này (6)</summary>

| Mã | Ý nghĩa |
|---|---|
| `FR-L01` | Ghi ai, lúc nào, làm gì, trạng thái trước/sau |
| `FR-L02` | Lịch sử không phụ thuộc dữ liệu hiện tại, không sửa/xóa được |
| `FR-W04` | Ủy quyền duyệt có thời hạn; nhắc quá hạn (SLA) |
| `NFR-04` | Truy vết – 100% thay đổi trạng thái có lịch sử; lịch sử không sửa/xóa được |
| `NFR-09` | Quan sát – Có log, mã theo dõi xuyên suốt để dò lỗi |
| `QĐ-10` | Lịch sử 2 lớp: lịch sử nghiệp vụ + lịch sử thay đổi từng trường; chỉ được thêm, không sửa |

</details>
<!-- GLOSSARY:END -->




---

## 1. Tổng quan

### 1.1 Mục tiêu
- **100% thay đổi trạng thái có bản ghi audit** (NFR-04), ghi **trong cùng transaction** với thay đổi nghiệp vụ – không có trường hợp "nghiệp vụ commit mà audit mất".
- Hai lớp (QĐ-10):
  1. **Audit nghiệp vụ** (`kind = BUSINESS`): hành động có ý nghĩa – submit, approve, reject, lock kỳ, ký xong… sinh từ domain event + gọi tường minh.
  2. **Audit kỹ thuật** (`kind = TECHNICAL`): diff `before/after` tự động cho entity gắn `@Audited` qua Hibernate event listener – bắt cả những thay đổi dev quên ghi audit tay.
- **Không phụ thuộc dữ liệu hiện hành** (FR-L02): lưu `actor_name_snapshot`, `from/to_status`, `before/after` jsonb.
- **Append-only**: DB role ứng dụng chỉ có `INSERT, SELECT`; trigger chặn UPDATE/DELETE; **hash-chain** phát hiện can thiệp.
- Tra cứu: timeline theo hồ sơ (gộp nghiệp vụ + kỹ thuật + phiên ký liên quan), lọc, export CSV, xác minh chuỗi hash.
- Ghi nhận **"attempt denied"** khi user cố thao tác bước duyệt không thuộc quyền.

### 1.2 Đáp ứng
FR-L01, FR-L02, NFR-04, NFR-09 (correlation_id), UC-07 luồng 3b, rủi ro "Audit bị sửa" (mục 9).

### 1.3 Ngoài phạm vi
SIEM/Log tập trung (Loki) – thuộc observability (F00); audit đọc (ai *xem* gì) – chỉ ghi cho AI interaction (F12) và export.

---

## 2. Phụ thuộc

| Hướng | Nội dung |
|---|---|
| Cần từ | F00: `DomainEvent`, `EventMetadata` (actor, correlationId), `CurrentUser`, `BusinessClock`. F01: `UserDirectory.fullNames` (fallback khi event thiếu tên), permission `Audit.*` |
| Cung cấp cho | Mọi module: `AuditAppender` (ghi tường minh), annotation `@Audited` + `@AuditRoot`. F03/F01: ghi `ATTEMPT_DENIED`. F12: ghi `AI_ADVICE_GENERATED`. FE: timeline API |

```mermaid
flowchart LR
    subgraph Cùng transaction
        MOD[module nghiệp vụ] -->|publishEvent| EV[DomainEvent]
        EV -->|@EventListener đồng bộ| BA[BusinessAuditListener]
        MOD -->|flush entity @Audited| HL[Hibernate PostInsert/PostUpdate listener]
        HL --> BUF[AuditBuffer theo transaction]
        BA --> BUF
        BUF -->|beforeCommit| W[AuditWriter + advisory lock + hash]
    end
    W --> T[(audit.audit_entry)]
    SEC[StepAuthorization 403] -->|REQUIRES_NEW| W
    API[AuditQuery API] --> T
```

---

## 3. Thiết kế domain

```mermaid
classDiagram
    class AuditEntry {
        +long id
        +Instant occurredAt
        +AuditKind kind
        +UUID actorId
        +String actorNameSnapshot
        +UUID onBehalfOf
        +String entityType
        +UUID entityId
        +String rootType
        +UUID rootId
        +String action
        +String fromStatus
        +String toStatus
        +String note
        +String correlationId
        +JsonNode before
        +JsonNode after
        +JsonNode payload
        +String prevHash
        +String hash
    }
    class AuditKind {
        <<enum>>
        BUSINESS
        TECHNICAL
        SECURITY
    }
    class AuditRecord {
        <<record>>
        draft chưa có id/hash
    }
    class AuditAppender {
        <<interface>>
        +append(AuditRecord)
        +appendInNewTx(AuditRecord)
    }
    class AuditBuffer {
        -List~AuditRecord~ pending
        +add(r)
        +drain()
    }
    class AuditWriter {
        +writeAll(List~AuditRecord~)
    }
    class HashChain {
        +compute(prevHash, AuditRecord, occurredAt, id) String
    }
    class EventAuditMapper {
        <<interface>>
        +supports(Class) boolean
        +map(DomainEvent) AuditRecord
    }
    class AuditDiffListener {
        +onPostInsert()
        +onPostUpdate()
        +onPostDelete()
    }
    AuditAppender <|.. AuditBuffer
    AuditBuffer --> AuditWriter : beforeCommit
    AuditWriter --> HashChain
    AuditDiffListener --> AuditBuffer
    EventAuditMapper --> AuditRecord
```

Không có máy trạng thái (bản ghi bất biến sau INSERT).

### 3.1 Danh mục `action` (chuẩn hóa, UPPER_SNAKE)

| Nhóm | Action |
|---|---|
| Vòng đời hồ sơ | `CREATED`, `UPDATED`, `SUBMITTED`, `CANCELLED`, `CLONED`, `ACTIVATED`, `EXPIRED`, `SUPERSEDED`, `EFFECTIVE`, `ISSUED`, `ADJUSTMENT_CREATED` |
| Workflow | `STEP_ASSIGNED`, `STEP_APPROVED`, `STEP_REJECTED`, `REVISION_REQUESTED`, `DOCUMENT_APPROVED`, `DOCUMENT_REJECTED`, `STEP_REASSIGNED` |
| Sản lượng/thanh toán | `PERIOD_LOCKED`, `PERIOD_REOPENED`, `SHEET_CALCULATED`, `LINE_ADJUSTED`, `SHEET_RECONCILED` |
| Ký | `SIGNING_STARTED`, `SIGNING_SENT`, `SIGNING_RETRY`, `SIGNING_COMPLETED`, `SIGNING_FAILED`, `SIGNING_CANCELLED`, `WEBHOOK_REJECTED` |
| Bảo mật | `ATTEMPT_DENIED`, `USER_SYNCED`, `ROLES_CHANGED`, `SOD_VIOLATION`. *(Đăng nhập thành công/thất bại, khóa tài khoản, refresh token bị dùng lại: ghi ở **Keycloak Events**, không ở audit app – F01 §11)* |
| Kỹ thuật | `ENTITY_INSERT`, `ENTITY_UPDATE`, `ENTITY_DELETE` |
| AI | `AI_ADVICE_GENERATED` |

---

## 4. Mô hình dữ liệu

```mermaid
erDiagram
    AUDIT_ENTRY {
        bigint id PK
        timestamptz occurred_at PK "partition key"
        text kind
        uuid actor_id
        text actor_name_snapshot
        uuid on_behalf_of
        text entity_type
        uuid entity_id
        text root_type
        uuid root_id
        text action
        text from_status
        text to_status
        text note
        text correlation_id
        jsonb before
        jsonb after
        jsonb payload
        text prev_hash
        text hash
    }
    AUDIT_CHAIN_HEAD {
        int id PK
        bigint last_id
        text last_hash
    }
    AUDIT_ENTRY ||--|| AUDIT_CHAIN_HEAD : "đầu chuỗi"
```

`root_type/root_id` = hồ sơ gốc để gộp timeline (vd entry của `SIGNING_SESSION` có root = `PAYMENT_SHEET/<id>`; entry của `STEP_INSTANCE` có root = hồ sơ được duyệt).

### 4.1 DDL – `V2026_10_27_0900__audit_init.sql`

```sql
CREATE SCHEMA IF NOT EXISTS audit;
CREATE SEQUENCE audit.audit_entry_id_seq;

CREATE TABLE audit.audit_entry (
    id                  bigint      NOT NULL DEFAULT nextval('audit.audit_entry_id_seq'),
    occurred_at         timestamptz NOT NULL,
    kind                text        NOT NULL,
    actor_id            uuid,                       -- null = system (scheduler, webhook)
    actor_name_snapshot text        NOT NULL,       -- "Hệ thống" cho system
    on_behalf_of        uuid,                       -- ủy quyền (FR-W04)
    entity_type         text        NOT NULL,
    entity_id           uuid        NOT NULL,
    root_type           text        NOT NULL,
    root_id             uuid        NOT NULL,
    action              text        NOT NULL,
    from_status         text,
    to_status           text,
    note                text,
    correlation_id      text,
    before              jsonb,
    after               jsonb,
    payload             jsonb,
    prev_hash           char(64)    NOT NULL,
    hash                char(64)    NOT NULL,
    PRIMARY KEY (id, occurred_at),
    CHECK (kind IN ('BUSINESS','TECHNICAL','SECURITY'))
) PARTITION BY RANGE (occurred_at);

CREATE INDEX ix_audit_root   ON audit.audit_entry (root_type, root_id, occurred_at);
CREATE INDEX ix_audit_entity ON audit.audit_entry (entity_type, entity_id, occurred_at);
CREATE INDEX ix_audit_actor  ON audit.audit_entry (actor_id, occurred_at);
CREATE INDEX ix_audit_corr   ON audit.audit_entry (correlation_id);

-- Partition: tạo trước 3 tháng, job F11 tạo tiếp hằng tháng
CREATE TABLE audit.audit_entry_2026_10 PARTITION OF audit.audit_entry
    FOR VALUES FROM ('2026-10-01') TO ('2026-11-01');
CREATE TABLE audit.audit_entry_2026_11 PARTITION OF audit.audit_entry
    FOR VALUES FROM ('2026-11-01') TO ('2026-12-01');
CREATE TABLE audit.audit_entry_2026_12 PARTITION OF audit.audit_entry
    FOR VALUES FROM ('2026-12-01') TO ('2027-01-01');
CREATE TABLE audit.audit_entry_default PARTITION OF audit.audit_entry DEFAULT;

-- Đầu chuỗi hash (1 dòng) – khóa bằng advisory lock khi ghi
CREATE TABLE audit.audit_chain_head (
    id        int PRIMARY KEY CHECK (id = 1),
    last_id   bigint,
    last_hash char(64) NOT NULL
);
INSERT INTO audit.audit_chain_head VALUES (1, NULL, repeat('0', 64));

-- Phòng thủ chiều sâu: cấm UPDATE/DELETE kể cả khi quyền bị cấp nhầm
CREATE OR REPLACE FUNCTION audit.forbid_mutation() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'audit_entry is append-only' USING ERRCODE = 'P0001';
END $$;
CREATE TRIGGER trg_audit_no_update BEFORE UPDATE OR DELETE ON audit.audit_entry
    FOR EACH ROW EXECUTE FUNCTION audit.forbid_mutation();
```

### 4.2 Phân quyền DB – `V2026_10_27_0910__audit_grants.sql`

Flyway chạy bằng role **`portflow_owner`**; ứng dụng kết nối bằng **`portflow_app`** (cấu hình `spring.flyway.user` ≠ `spring.datasource.username`).

```sql
-- role được tạo bởi script init của container (compose) hoặc DBA
GRANT USAGE ON SCHEMA audit TO portflow_app;
GRANT SELECT, INSERT ON audit.audit_entry TO portflow_app;       -- NFR-04: không UPDATE/DELETE
GRANT SELECT, UPDATE ON audit.audit_chain_head TO portflow_app;  -- chỉ bảng head được UPDATE
GRANT USAGE ON SEQUENCE audit.audit_entry_id_seq TO portflow_app;
REVOKE UPDATE, DELETE, TRUNCATE ON audit.audit_entry FROM portflow_app;
ALTER DEFAULT PRIVILEGES IN SCHEMA audit GRANT SELECT, INSERT ON TABLES TO portflow_app;
```

> Dev local có thể dùng chung một user; CI integration test **bắt buộc** chạy với hai role để kiểm chứng NFR-04.

---

## 5. API

| Method | Path | Permission | Idempotency | Mô tả |
|---|---|---|---|---|
| GET | `/api/v1/audit/timeline?rootType&rootId&kinds=BUSINESS,TECHNICAL` | `Audit.Read` + quyền đọc hồ sơ gốc (`hasPermission(#rootId, #rootType, 'read')`) | – | Timeline gộp của 1 hồ sơ |
| GET | `/api/v1/audit?entityType&entityId&actorId&action&from&to&correlationId&page&size` | `Audit.ReadAll` | – | Tìm kiếm tổng quát |
| GET | `/api/v1/audit/{id}` | như timeline | – | Chi tiết (before/after đầy đủ) |
| GET | `/api/v1/audit/export?rootType&rootId` hoặc `?from&to` | `Audit.Export` | – | CSV (stream), ghi audit `EXPORTED` |
| POST | `/api/v1/audit/verify-chain` `{from,to}` | `System.Admin` | – | Xác minh hash-chain; trả vị trí gãy đầu tiên |

Không có POST/PUT/DELETE tạo/sửa audit từ bên ngoài.

### 5.1 Ví dụ timeline

`GET /api/v1/audit/timeline?rootType=CONTRACT&rootId=0193...`
```json
{
  "root": { "type": "CONTRACT", "id": "0193..." },
  "items": [
    {
      "id": 10452, "occurredAt": "2026-11-10T02:15:03Z", "kind": "BUSINESS",
      "actor": { "id": "0192...", "name": "Trần Thị Bình", "onBehalfOf": null },
      "entity": { "type": "STEP_INSTANCE", "id": "0194..." },
      "action": "STEP_APPROVED", "fromStatus": "PENDING", "toStatus": "COMPLETED",
      "note": "Đồng ý, chuyển Pháp chế", "correlationId": "6f1c...",
      "payload": { "stepOrder": 1, "stepName": "Rà soát KD" },
      "children": [
        { "id": 10453, "kind": "TECHNICAL", "action": "ENTITY_UPDATE", "entity": { "type": "CONTRACT", "id": "0193..." },
          "changes": [ { "field": "status", "before": "SUBMITTED", "after": "UNDER_REVIEW" } ] }
      ]
    }
  ],
  "total": 14
}
```
Gom nhóm: các entry `TECHNICAL` có cùng `correlation_id` và cùng transaction (± 1s) với một entry `BUSINESS` được lồng vào `children` để UI mở rộng.

### 5.2 Ví dụ verify-chain

```json
200 { "from": "2026-11-01", "to": "2026-11-30", "checked": 48211, "valid": false,
      "firstBrokenId": 31007, "expectedHash": "9ad1...", "actualHash": "77c0..." }
```

### 5.3 Mã lỗi `AUD_`

| Code | HTTP | Khi nào |
|---|---|---|
| `AUD_ROOT_NOT_FOUND` | 404 | Hồ sơ gốc không tồn tại / không có audit |
| `AUD_RANGE_TOO_LARGE` | 422 | Export/verify > 31 ngày (giới hạn tải) |
| `AUD_FORBIDDEN` | 403 | Không có quyền đọc hồ sơ gốc |
| `AUD_WRITE_FAILED` | 500 | Ghi audit lỗi → **rollback cả nghiệp vụ** (cố ý) |

---

## 6. Luồng xử lý

### 6.1 Ghi audit nghiệp vụ + kỹ thuật trong cùng transaction

```mermaid
sequenceDiagram
    participant H as ApproveStepHandler
    participant HB as Hibernate flush
    participant DL as AuditDiffListener
    participant EP as ApplicationEventPublisher
    participant BL as BusinessAuditListener
    participant BUF as AuditBuffer (tx-scoped)
    participant W as AuditWriter
    participant DB as PostgreSQL

    H->>EP: publishEvent(StepCompleted, DocumentApproved)
    EP->>BL: @EventListener (đồng bộ, cùng tx)
    BL->>BUF: add(BUSINESS STEP_APPROVED, DOCUMENT_APPROVED)
    H->>HB: flush (commit bắt đầu)
    HB->>DL: onPostUpdate(Contract: status SUBMITTED→APPROVED)
    DL->>BUF: add(TECHNICAL ENTITY_UPDATE diff)
    Note over BUF,W: TransactionSynchronization.beforeCommit
    BUF->>W: writeAll(records)
    W->>DB: SELECT pg_advisory_xact_lock(hashtext('audit_chain'))
    W->>DB: SELECT last_hash FROM audit_chain_head FOR UPDATE
    loop từng record
        W->>W: id=nextval · hash=sha256(prev || canonical(record))
    end
    W->>DB: INSERT audit_entry (batch) · UPDATE chain_head
    DB-->>H: COMMIT (nghiệp vụ + audit + event_publication cùng lúc)
```

Lưu ý hiện thực: trong `beforeCommit` Hibernate đã flush xong; listener của Hibernate **không** dùng `Session.persist` (đang flush) mà đẩy vào `AuditBuffer`; `AuditWriter` ghi bằng `JdbcClient` trên cùng connection (do `DataSourceTransactionManager`/`JpaTransactionManager` chia sẻ). Thứ tự synchronization: đăng ký `AuditBuffer` với `Ordered.LOWEST_PRECEDENCE` để chạy sau flush.

### 6.2 Ghi "attempt denied" (403) – transaction riêng

```mermaid
sequenceDiagram
    actor U as User không phải assignee
    participant SA as StepAuthorization
    participant AA as AuditAppender
    participant DB as PostgreSQL
    U->>SA: canAct(stepId)
    SA->>SA: user ∉ assignees & không có ủy quyền
    SA->>AA: appendInNewTx(SECURITY ATTEMPT_DENIED, entity=STEP_INSTANCE, root=hồ sơ)
    AA->>DB: REQUIRES_NEW: lock chain · INSERT · COMMIT
    SA-->>U: false → 403 WF_NOT_ASSIGNEE
```
Lý do REQUIRES_NEW: request bị từ chối → transaction chính (nếu có) rollback, nhưng bản ghi từ chối phải còn. Chống spam: tối đa 1 bản ghi `ATTEMPT_DENIED` / (user, step) / phút (cache Caffeine).

### 6.3 Xác minh hash-chain

```mermaid
sequenceDiagram
    actor A as Admin
    participant V as ChainVerifier
    participant DB as audit_entry
    A->>V: POST /audit/verify-chain {from,to}
    V->>DB: SELECT hash FROM audit_entry WHERE id < firstId ORDER BY id DESC LIMIT 1
    loop stream ORDER BY id (fetch 5000)
        V->>V: expected = sha256(prev || canonical(row))
        alt expected ≠ row.hash hoặc row.prev_hash ≠ prev
            V-->>A: valid=false, firstBrokenId
        end
        V->>V: prev = row.hash
    end
    V-->>A: valid=true, checked=N
```

### 6.4 Export CSV

`StreamingResponseBody` + `JdbcClient` fetch size 1000; cột: `occurred_at (Asia/Ho_Chi_Minh), actor, on_behalf_of, entity_type, entity_id, action, from_status, to_status, note, correlation_id, hash`. Ghi audit `EXPORTED` (actor, phạm vi). BOM UTF-8 để Excel đọc tiếng Việt.

---

## 7. Sự kiện

### 7.1 Consumed (đồng bộ, in-process, cùng transaction)

| Event | Action ghi | entity → root |
|---|---|---|
| `StepAssigned` | `STEP_ASSIGNED` (payload: assigneeIds, dueAt) | STEP_INSTANCE → document |
| `StepCompleted` | `STEP_APPROVED` / `STEP_REJECTED` / `REVISION_REQUESTED` | STEP_INSTANCE → document |
| `DocumentApproved` / `DocumentRejected` / `RevisionRequested` | `DOCUMENT_*` | document → document |
| `ContractActivated` / `ContractExpired` | `ACTIVATED` / `EXPIRED` (actor = system) | CONTRACT |
| `AddendumEffective` | `EFFECTIVE` | ADDENDUM → CONTRACT |
| `PriceListEffective` / `PriceListSuperseded` | `EFFECTIVE` / `SUPERSEDED` | PRICE_LIST |
| `VolumePeriodLocked` / `VolumePeriodReopened` | `PERIOD_LOCKED` / `PERIOD_REOPENED` (note = reason) | VOLUME_PERIOD → CONTRACT |
| `PaymentSheetCalculated` / `PaymentSheetIssued` | `SHEET_CALCULATED` / `ISSUED` | PAYMENT_SHEET |
| `SigningCompleted` / `SigningFailed` | `SIGNING_COMPLETED` / `SIGNING_FAILED` (payload fileHash/error) | SIGNING_SESSION → document |
| `CustomerSuspended` | `SUSPENDED` | CUSTOMER |
| `UserRolesChanged`, `UserDeactivated`, `Delegation*` | `ROLES_CHANGED`, … | APP_USER |

Mỗi event có `EventAuditMapper` riêng nằm **trong module audit** (`audit.application.mappers`), import event từ `<module>.api.events` – hướng phụ thuộc hợp lệ (audit → api của module khác). Event chưa có mapper → `GenericEventAuditMapper` (action = tên event UPPER_SNAKE, payload = toàn bộ event) + log WARN để dev bổ sung.

> Vì sao **không** consume audit qua RabbitMQ? Audit qua broker là async → có cửa sổ nghiệp vụ đã commit mà audit chưa có (vi phạm NFR-04 nếu worker chết). Audit nghiệp vụ phải đồng bộ cùng transaction.

### 7.2 Published
Không phát event nghiệp vụ. Metric: `audit_entries_written_total{kind}`, `audit_chain_lock_wait_seconds`.

---

## 8. Business rules & validation

| Rule | Nơi thực thi | Cách test |
|---|---|---|
| Mọi chuyển trạng thái có audit (NFR-04) | Event mapper + listener kỹ thuật cho cột `status` | `AuditCoverageIT`: chạy kịch bản M3, với mỗi bản ghi đổi status trong DB có ≥1 audit BUSINESS cùng entity & to_status |
| Audit cùng transaction: nghiệp vụ rollback → không audit; audit lỗi → nghiệp vụ rollback | `AuditBuffer.beforeCommit` | IT ép lỗi ở cả hai phía |
| Ứng dụng không UPDATE/DELETE được audit | GRANT + trigger | IT với role `portflow_app`: `UPDATE` → lỗi `42501`/`P0001` |
| `actor_name_snapshot` không đổi khi user đổi tên | snapshot lúc ghi | IT đổi tên user → timeline cũ giữ tên cũ |
| Hash-chain liên tục | `AuditWriter` + advisory lock | `ChainVerifierIT`: sửa 1 dòng bằng superuser → verify báo `firstBrokenId` |
| Diff không chứa dữ liệu nhạy cảm (`password_hash`, token) | `@AuditIgnore` trên field + denylist toàn cục | unit |
| Entity cần audit kỹ thuật phải gắn `@Audited` (Contract, Addendum, PriceList(+line), VolumePeriod, VolumeRecord, PaymentSheet(+line), SigningSession, WorkflowDefinition, Customer, AppUser, Role) | ArchUnit: class trong danh sách aggregate root có `@Audited` | ArchitectureTest |
| Entity con (line) ghi root = cha | `@AuditRoot(type="PAYMENT_SHEET", idField="sheetId")` | unit |
| Ghi ATTEMPT_DENIED kể cả khi request bị 403 | REQUIRES_NEW | IT AC5 F01 |

### 8.1 Canonical form để hash

```
canonical = id | occurredAt(ISO-8601 UTC, micro) | kind | actorId | actorNameSnapshot | onBehalfOf
          | entityType | entityId | rootType | rootId | action | fromStatus | toStatus | note
          | correlationId | jcs(before) | jcs(after) | jcs(payload)
hash = hex(sha256(prev_hash || canonical))
```
`jcs` = JSON Canonicalization (RFC 8785: key sắp xếp, không khoảng trắng). Null → chuỗi rỗng. Đọc lại từ DB phải ra cùng canonical → `occurred_at` cắt về micro giây **trước** khi hash (Postgres lưu micro).

---

## 9. Đồng thời, bảo mật, hiệu năng

- **Tuần tự hóa hash-chain**: `pg_advisory_xact_lock` giữ đến commit → mọi transaction có audit bị tuần tự ở **cuối** transaction. Với tải doanh nghiệp vừa (vài chục write/s) chấp nhận được. Đo `audit_chain_lock_wait_seconds`; nếu p95 > 50 ms → **phương án B**: ghi audit với `hash = NULL`, job "seal" mỗi 5 giây tính chain theo `id` (vẫn append-only vì job chỉ ghi vào bảng `audit_seal(id, hash)` riêng). Chốt phương án sau đo ở S3.
- **Deadlock**: advisory lock luôn lấy **sau cùng** (beforeCommit) và chỉ một khóa → không tạo chu trình với row lock nghiệp vụ.
- **Hiệu năng đọc**: index `(root_type, root_id, occurred_at)`; partition pruning khi lọc `from/to`; timeline mặc định 200 mục, phân trang.
- **Dung lượng**: diff chỉ lưu **field thay đổi** (`before`/`after` là object con), bỏ field `updated_at/version`; partition cũ > 24 tháng có thể detach sang lưu trữ lạnh (không xóa).
- **Bảo mật**: timeline kiểm tra quyền đọc hồ sơ gốc (scope phòng ban); `Audit.ReadAll` chỉ BGĐ/Admin; export ghi audit; mask MST trong `payload` khi export cho role không phải BGĐ (tùy chọn).
- **Không ghi**: mật khẩu, JWT, refresh token, nội dung tệp, prompt AI đầy đủ (chỉ hash + tóm tắt – chi tiết ở `ai.ai_interaction`).

---

## 10. Cấu trúc package & class chính

```
com.portflow.audit
├── api/
│   ├── AuditAppender.java, AuditRecord.java, AuditKind.java
│   ├── Audited.java, AuditIgnore.java, AuditRoot.java      # annotation dùng bởi module khác
├── domain/        AuditEntry, HashChain, Canonicalizer
├── application/
│   ├── BusinessAuditListener.java
│   ├── mappers/   WorkflowEventMappers, ContractEventMappers, PricingEventMappers, ... GenericEventAuditMapper
│   ├── AuditBuffer.java, AuditWriter.java
│   ├── TimelineQueryService.java, AuditSearchService.java, AuditExportService.java, ChainVerifier.java
├── infrastructure/
│   ├── AuditDiffListener.java (PostInsert/PostUpdate/PostDeleteEventListener)
│   ├── HibernateListenerRegistrar.java (Integrator / EventListenerRegistry)
│   ├── AuditJdbcRepository.java
│   └── PartitionMaintenanceJob.java   # tạo partition tháng tới (chạy trên worker, ShedLock)
└── web/           AuditController
```

```java
public interface AuditAppender {
    /** Ghi trong transaction hiện tại (bắt buộc đang có tx). */
    void append(AuditRecord record);
    /** Ghi trong transaction mới – cho trường hợp request sẽ bị từ chối/rollback. */
    void appendInNewTx(AuditRecord record);
}

public record AuditRecord(AuditKind kind, String entityType, UUID entityId,
                          String rootType, UUID rootId, String action,
                          String fromStatus, String toStatus, String note,
                          Map<String, Object> payload, JsonNode before, JsonNode after,
                          UUID actorId, String actorName, UUID onBehalfOf, String correlationId) {
    public static Builder business(String entityType, UUID entityId, String action) { ... }
}

public interface EventAuditMapper<E extends DomainEvent> {
    Class<E> eventType();
    List<AuditRecord> map(E event);
}

@Target(TYPE) @Retention(RUNTIME)
public @interface Audited { String entityType(); }

@Target(TYPE) @Retention(RUNTIME)
public @interface AuditRoot { String type(); String idField(); }  // cho entity con
```

```java
@Component
class AuditDiffListener implements PostUpdateEventListener, PostInsertEventListener, PostDeleteEventListener {
    public void onPostUpdate(PostUpdateEvent e) {
        var meta = AuditMeta.of(e.getEntity().getClass());   // null nếu không @Audited
        if (meta == null) return;
        int[] dirty = e.getDirtyProperties();
        var before = diffObject(e.getPersister(), e.getOldState(), dirty, meta.ignored());
        var after  = diffObject(e.getPersister(), e.getState(), dirty, meta.ignored());
        if (before.isEmpty()) return;
        buffer.add(AuditRecord.technical(meta, e.getId(), "ENTITY_UPDATE", before, after));
    }
    public boolean requiresPostCommitHandling(EntityPersister p) { return false; }
}
```

---

## 11. Test plan & tiêu chí nghiệm thu

### 11.1 Unit
- `CanonicalizerTest`: thứ tự key, null, số thập phân `1.50` vs `1.5` (dùng chuỗi `toPlainString`), micro giây.
- `HashChainTest`: chuỗi 3 bản ghi, sửa giữa → phát hiện.
- `EventAuditMapperTest` cho từng event §7.1.
- `AuditDiffListenerTest`: chỉ field thay đổi, bỏ `@AuditIgnore`.

### 11.2 Integration
- `AuditTransactionalIT`: nghiệp vụ rollback → 0 audit; ép `AuditWriter` lỗi → nghiệp vụ rollback.
- `AuditAppendOnlyIT`: kết nối `portflow_app` → `UPDATE`/`DELETE` thất bại.
- `ChainVerifierIT`: 1.000 bản ghi song song (20 thread) → verify valid; sửa 1 dòng bằng owner (tắt trigger tạm) → phát hiện.
- `TimelineIT`: kịch bản hợp đồng 3 bước + ký → timeline đủ mục, `children` gom đúng.
- `AttemptDeniedIT`: user không phải assignee → 403 và có 1 audit SECURITY.
- `AuditCoverageIT` (S5): kiểm NFR-04 trên toàn kịch bản demo.

### 11.3 Acceptance criteria

| # | Given | When | Then |
|---|---|---|---|
| AC1 | Hợp đồng đi hết 3 bước duyệt | Mở timeline | Thấy SUBMITTED, 3× STEP_ASSIGNED, 3× STEP_APPROVED, DOCUMENT_APPROVED theo thứ tự thời gian, mỗi mục có người + thời điểm + ghi chú |
| AC2 | User "Trần Thị Bình" đã duyệt | Admin đổi tên thành "Trần T. Bình" | Timeline vẫn hiển thị "Trần Thị Bình" |
| AC3 | Ứng dụng chạy bằng role `portflow_app` | Thực thi `UPDATE audit.audit_entry ...` | Lỗi quyền; dữ liệu không đổi |
| AC4 | Ai đó sửa trực tiếp 1 bản ghi audit bằng superuser | Admin chạy verify-chain | `valid=false`, `firstBrokenId` đúng bản ghi bị sửa |
| AC5 | Dev quên gọi audit tay khi đổi `Contract.paymentTerms` | Cập nhật hợp đồng Draft | Có bản ghi TECHNICAL `ENTITY_UPDATE` với before/after của `paymentTerms` |
| AC6 | Kế toán cần nộp kiểm toán | Export CSV hồ sơ | File mở đúng tiếng Việt trong Excel, có cột hash |

---

## 12. Task breakdown

| ID | Mô tả | SP | Sprint | Người | Phụ thuộc |
|---|---|---|---|---|---|
| F10-T01 | Schema audit, partition, trigger, grants, hai DB role (compose init script) | 2 | S2 | BE3 | F00-T06 |
| F10-T02 | `AuditRecord`, `AuditAppender`, `AuditBuffer` (TransactionSynchronization), `AuditWriter` (chưa hash) | 3 | S2 | BE3 | T01 |
| F10-T03 | `BusinessAuditListener` + mapper cho event workflow & contract (đủ cho M1) | 3 | S2 | BE3 | F03/F04 events |
| F10-T04 | API timeline + search cơ bản | 2 | S2 | BE3 | T02 |
| F10-T05 | `appendInNewTx` + ATTEMPT_DENIED tích hợp `StepAuthorization` | 1 | S2 | BE3 | F01-T07 |
| F10-T06 | Hash-chain + canonicalizer + verify endpoint + đo lock wait | 3 | S3 | BE3 | T02 |
| F10-T07 | `AuditDiffListener` (Hibernate integrator) + `@Audited`/`@AuditIgnore`/`@AuditRoot` + ArchUnit rule | 5 | S3 | BE3 | T02 |
| F10-T08 | Mapper cho pricing, volume, billing, esign events; timeline gom `children` | 3 | S3–S4 | BE3 | các module |
| F10-T09 | PartitionMaintenanceJob (worker + ShedLock) | 1 | S3 | BE3 | F11 |
| F10-T10 | `AuditCoverageIT` toàn kịch bản demo | 2 | S5 | BE3 | M3 |
| F10-T11 | Export CSV streaming + audit EXPORTED | 2 | S6 | BE3 | T04 |

---

## 13. Rủi ro & lưu ý triển khai

| Rủi ro | Biện pháp |
|---|---|
| Hibernate listener ghi audit trong lúc flush gây `ConcurrentModificationException`/re-flush | Không persist trong listener; đẩy vào buffer, ghi bằng JDBC ở `beforeCommit` |
| Hash-chain thành nút cổ chai | Đo ở S3; phương án B "seal" bất đồng bộ (§9) |
| Module mới quên mapper event → audit chung chung | `GenericEventAuditMapper` + WARN log + `AuditCoverageIT` |
| Partition tháng mới chưa tạo → insert vào `default` | Job tạo trước 2 tháng + cảnh báo khi `default` có dữ liệu |
| Timestamp làm tròn khác nhau giữa Java (nano) và Postgres (micro) làm hash sai khi verify | Cắt `Instant` về micro trước khi hash và trước khi INSERT |
| Hai DB role làm dev local phức tạp | Script `docker/postgres/init.sql` tạo sẵn role; README hướng dẫn |
| Audit "noise" từ diff kỹ thuật làm timeline khó đọc | Mặc định UI chỉ hiện BUSINESS, TECHNICAL lồng trong `children` |
