# F09 – Notification (Thông báo bất đồng bộ & Realtime)

> **Cập nhật:** 24/12/2026 · **Nền code hiện tại:** `.NET 10` (`PortFlow.Notification`) + `React 19 / TypeScript` (`src/features/notifications`) · **Schema DB:** `notification`
> Liên quan: [F03](F03-workflow-engine.md) · [F04](F04-contract-addendum.md) · [F05](F05-catalog-pricing.md) · [F07](F07-billing.md) · [F08](F08-esign.md) · [F11](F11-scheduler.md)

> **Cập nhật triển khai thực tế (24/12/2026 — đồng bộ code .NET 10 & React 19):**
> - **Đầy đủ consumer nghiệp vụ qua RabbitMQ + Outbox:** Hỗ trợ thông báo duyệt/trả sửa/từ chối (`Workflow`), quá hạn SLA (`SlaScanner`), ký điện tử thành công/thất bại cho Hợp đồng, Phụ lục & Bảng thanh toán (`ContractSigningNotificationHandler`), nhắc hạn Hợp đồng & Bảng giá (`PriceListExpiryRecipients`), phát hành/sai lệch Bảng thanh toán (`Billing`).
> - **Đẩy tức thời qua WebSocket/SignalR:** WebSocket được bật trước middleware auth ở `PortFlow.Host` để chuông thông báo (`NotificationBell.tsx`) cập nhật badge chưa đọc theo thời gian thực.
> - **Deep-link & tự động đánh dấu đã đọc thông minh:**
>   - Hỗ trợ bộ lọc thông báo và deep-link chính xác tới `/review/...`, `/contracts/...`, `/pricing/...`, `/billing/...`, `/volume/...` (`notificationLink.ts`).
>   - Tự động đánh dấu đã đọc khi người dùng bấm **`Xem chi tiết`** trên chuông thông báo **VÀ** tự động gọi `markDocumentNotificationsRead(documentId)` ngay sau khi người dùng xử lý hồ sơ (`Duyệt`, `Duyệt & Ký`, `Yêu cầu sửa`, `Từ chối` trong `ApprovalActionModal`, hoặc `Lưu & gửi lại duyệt` trong `ContractForm`) để không còn thông báo cũ sáng đỏ sau khi đã xử lý xong.
> - *(Các mục chi tiết bên dưới giữ lại làm đặc tả kiến trúc & thiết kế gốc; lưu ý tên package Java trong tài liệu gốc tương ứng với `PortFlow.Notification` trên .NET 10.)*

<!-- GLOSSARY:BEGIN -->
> 📖 **Chú thích mã ký hiệu.** `FR` = yêu cầu chức năng · `NFR` = yêu cầu phi chức năng · `CTR` = quy tắc Hợp đồng · `PRC` = quy tắc Bảng giá · `PAY` = quy tắc Bảng thanh toán · `APR` = quy tắc Phê duyệt · `QĐ` = quyết định thiết kế · `Q` = câu hỏi mở.

<details>
<summary>Các mã dùng trong file này (6)</summary>

| Mã | Ý nghĩa |
|---|---|
| `FR-N01` | Thông báo: cần xử lý, bị từ chối, đã duyệt, ký xong, sắp hết hạn |
| `FR-N02` | Xem danh sách, đánh dấu đã đọc, hiện ngay trên màn hình |
| `NFR-03` | Tin cậy sự kiện – Đã lưu thì thông báo/sự kiện không bao giờ bị mất, kể cả khi máy chủ tin nhắn sập |
| `NFR-09` | Quan sát – Có log, mã theo dõi xuyên suốt để dò lỗi |
| `NFR-10` | Chịu lỗi – Thông báo / ký điện tử lỗi không chặn nghiệp vụ chính |
| `QĐ-07` | Gửi sự kiện qua Outbox để không bao giờ mất sự kiện |

</details>
<!-- GLOSSARY:END -->




---

## 1. Tổng quan

### 1.1 Mục tiêu
Module **consumer thuần túy**: nhận domain event → tra `NotificationRule` → xác định người nhận → tạo bản ghi `notification` → đẩy real-time qua WebSocket/STOMP cho user đang online. Lỗi notification **không bao giờ** chặn hay rollback nghiệp vụ chính.

### 1.2 Thông tin

| Mục | Giá trị |
|---|---|
| Độ khó | ★★☆☆☆ |
| MoSCoW | MUST (in-app + real-time) · COULD (email) |
| FR | FR-N01 (các loại thông báo), FR-N02 (async, danh sách, đã đọc, real-time) |
| NFR | NFR-03 (at-least-once + consumer idempotent), NFR-10 (graceful degradation), NFR-09 (correlation-id) |
| Quyết định | QĐ-07 (outbox + inbox) |

### 1.3 Ngoài phạm vi
- Email/SMS/Zalo (thiết kế chừa `channel`, hiện thực sau – §9.4).
- Tùy chỉnh template bởi người dùng cuối (Admin sửa template qua DB là đủ).
- Gom nhóm/digest thông báo.

### 1.4 Hai giai đoạn

| Giai đoạn | Sprint | Cơ chế nhận event | Lý do |
|---|---|---|---|
| Phase 1 | S2 | `@ApplicationModuleListener` (Spring Modulith – async, transaction riêng, Event Publication Registry đảm bảo at-least-once) | Có thông báo cho M1 mà chưa cần broker |
| Phase 2 | S3 | `@RabbitListener` trên queue `notification.events` (event được externalize bởi F00) + inbox | Đúng kiến trúc "Notification nhận event bất đồng bộ", chạy ở profile `worker`, tách được thành service riêng |

Cả hai phase gọi chung `NotificationDispatcher.handle(envelope)` → đổi phase chỉ đổi adapter đầu vào.

---

## 2. Phụ thuộc

| Hướng | Module | Nội dung |
|---|---|---|
| Cần | `shared` (F00) | `EventMetadata`, inbox helper `@IdempotentConsumer`, RabbitMQ config, correlation-id |
| Cần | `identity` (F01) | `UserDirectory.findActiveByRole`, `findActiveByRoleInDepartment`, `isActive`, xác thực JWT cho STOMP CONNECT |
| Cần (event) | workflow, contract, pricing, volume, billing, esign, scheduler | Các event §7.2 |
| Cung cấp | FE | REST API + STOMP `/user/queue/notifications` |
| Cung cấp | audit (tùy chọn) | không phát event nghiệp vụ |

```mermaid
flowchart LR
    WF[workflow] -- events --> OB[(event_publication / outbox)]
    CON[contract/scheduler] --> OB
    PRC[pricing] --> OB
    VOL[volume] --> OB
    BIL[billing] --> OB
    SIG[esign] --> OB
    OB -- Phase1: ApplicationModuleListener --> N
    OB -- Phase2: externalize --> MQ[[RabbitMQ portflow.events]] --> N
    subgraph N[notification]
      D[Dispatcher] --> R[RuleRegistry + RecipientResolver] --> T[TemplateRenderer] --> S[(notification)]
      S --> P[Pusher STOMP]
    end
    ID[identity.UserDirectory] --> R
    P --> FE[Web SPA]
```

---

## 3. Thiết kế domain

### 3.1 Class diagram

```mermaid
classDiagram
    class Notification {
      +UUID id
      +UUID userId
      +NotificationType type
      +String title
      +String body
      +String link
      +String entityType
      +UUID entityId
      +Severity severity
      +boolean read
      +Instant readAt
      +UUID sourceEventId
      +Instant createdAt
      +markRead(clock)
    }
    class NotificationRule {
      +String eventType
      +NotificationType type
      +String recipientStrategy
      +String templateCode
      +boolean enabled
      +Set~Channel~ channels
    }
    class NotificationTemplate {
      +String code
      +String locale
      +String titleTemplate
      +String bodyTemplate
      +String linkTemplate
    }
    class RecipientResolver {
      <<interface>>
      +strategy() String
      +resolve(EventEnvelope) Set~UUID~
    }
    class NotificationDispatcher {
      +handle(EventEnvelope)
    }
    class TemplateRenderer {
      +render(template, Map vars) Rendered
    }
    class NotificationPusher {
      <<interface>>
      +push(UUID userId, NotificationDto)
    }
    NotificationDispatcher --> NotificationRule
    NotificationDispatcher --> RecipientResolver
    NotificationDispatcher --> TemplateRenderer
    NotificationDispatcher --> NotificationPusher
    NotificationRule --> NotificationTemplate
    NotificationDispatcher ..> Notification : creates
```

### 3.2 Trạng thái
`Notification` chỉ có `read: false → true` (một chiều, không "đánh dấu chưa đọc" ở v1). Không cần máy trạng thái.

### 3.3 Bảng rule (seed) – event → loại → người nhận

| eventType | NotificationType | Recipient strategy | Ví dụ tiêu đề (vi) |
|---|---|---|---|
| `StepAssigned` | `TASK_ASSIGNED` | `ASSIGNEES` (`assigneeIds`) | "Cần bạn duyệt: Hợp đồng HD-2026-0012" |
| `DocumentApproved` | `DOCUMENT_APPROVED` | `SUBMITTER` | "Hợp đồng HD-2026-0012 đã được phê duyệt" |
| `DocumentRejected` | `DOCUMENT_REJECTED` | `SUBMITTER` | "Hợp đồng HD-2026-0012 bị từ chối" |
| `RevisionRequested` | `REVISION_REQUESTED` | `SUBMITTER` | "Hợp đồng HD-2026-0012 cần chỉnh sửa" |
| `StepOverdue` (S5) | `TASK_OVERDUE` | `ASSIGNEES` | "Quá hạn xử lý: …" |
| `SigningCompleted` | `SIGNING_COMPLETED` | `SUBMITTER_AND_SIGNERS` | "Đã ký xong: Bảng thanh toán BTT-2026-11-003" |
| `SigningFailed` | `SIGNING_FAILED` | `SUBMITTER_AND_SIGNERS` | "Ký thất bại: … (lý do)" |
| `ContractActivated` | `CONTRACT_ACTIVATED` | `CONTRACT_OWNER` | "Hợp đồng … đã có hiệu lực" |
| `ContractExpiringSoon` | `CONTRACT_EXPIRING` | `CONTRACT_OWNER_AND_SALES_MANAGER` | "Hợp đồng … còn 15 ngày hết hạn" |
| `PriceListExpiringSoon` | `PRICELIST_EXPIRING` | `PRICELIST_OWNER_AND_SALES_MANAGER` | "Bảng giá … còn 7 ngày hết hạn" |
| `VolumePeriodLocked` | `VOLUME_LOCKED` | `ROLE:ACCOUNTANT` | "Kỳ sản lượng 11/2026 – HD-… đã khóa, có thể lập bảng thanh toán" |
| `VolumePeriodReopened` | `VOLUME_REOPENED` | `ROLE:ACCOUNTANT` | "Kỳ sản lượng … được mở lại: (lý do)" |
| `PaymentSheetIssued` | `PAYMENT_ISSUED` | `SUBMITTER` + `CONTRACT_OWNER` | "Bảng thanh toán … đã phát hành" |
| `SigningPendingManualRetry` | `ADMIN_ALERT` | `ROLE:SYSTEM_ADMIN` | "Gửi ký thất bại nhiều lần, cần thử lại thủ công" |

**Nguồn dữ liệu cho resolver – nguyên tắc "event tự đủ"**: event mang sẵn `submitterId`, `assigneeIds`, `ownerId`, `signerIds`, `summary` để Notification **không gọi ngược** module nguồn (tránh phụ thuộc, tránh lỗi khi module nguồn chậm). Chỉ gọi `identity.UserDirectory` cho strategy theo role (`ROLE:*`, `*_SALES_MANAGER`).

| Strategy | Cách resolve |
|---|---|
| `ASSIGNEES` | `event.assigneeIds` |
| `SUBMITTER` | `event.submitterId` |
| `SUBMITTER_AND_SIGNERS` | `event.submitterId ∪ event.signerIds` |
| `CONTRACT_OWNER` | `event.ownerId` |
| `CONTRACT_OWNER_AND_SALES_MANAGER` | `ownerId ∪ UserDirectory.findActiveByRoleInDepartment("SALES_MANAGER", event.departmentId)` |
| `ROLE:<code>` | `UserDirectory.findActiveByRole(code)` |

Sau resolve: lọc `isActive`, bỏ `actorId` của event (không tự thông báo cho người vừa thao tác), loại trùng.

---

## 4. Mô hình dữ liệu

```mermaid
erDiagram
    NOTIFICATION_RULE }o--|| NOTIFICATION_TEMPLATE : uses
    NOTIFICATION {
      uuid id PK
      uuid user_id
      text type
      text title
      text body
      text link
      text entity_type
      uuid entity_id
      text severity
      boolean is_read
      timestamptz read_at
      uuid source_event_id
      timestamptz created_at
    }
    NOTIFICATION_RULE {
      text event_type PK
      text notification_type
      text recipient_strategy
      text template_code FK
      boolean enabled
      text_array channels
    }
    NOTIFICATION_TEMPLATE {
      text code PK
      text locale PK
      text title_template
      text body_template
      text link_template
    }
    INBOX_MESSAGE {
      text message_id PK
      text consumer PK
      timestamptz processed_at
    }
```

> `inbox_message` thuộc `shared` (F00, BE1) – dùng chung cho mọi consumer; ghi ở đây để đầy đủ.

**File:** `V2026_10_27_0900__notification_init.sql`

```sql
CREATE SCHEMA IF NOT EXISTS notification;

CREATE TABLE notification.notification_template (
    code            text NOT NULL,
    locale          text NOT NULL DEFAULT 'vi',
    title_template  text NOT NULL,
    body_template   text NOT NULL,
    link_template   text,
    updated_at      timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (code, locale)
);

CREATE TABLE notification.notification_rule (
    event_type          text PRIMARY KEY,
    notification_type   text    NOT NULL,
    recipient_strategy  text    NOT NULL,
    template_code       text    NOT NULL,
    severity            text    NOT NULL DEFAULT 'INFO',
    enabled             boolean NOT NULL DEFAULT true,
    channels            text[]  NOT NULL DEFAULT ARRAY['IN_APP'],
    CONSTRAINT ck_nr_severity CHECK (severity IN ('INFO','WARNING','CRITICAL')),
    CONSTRAINT ck_nr_channels CHECK (channels <@ ARRAY['IN_APP','EMAIL']::text[])
);

CREATE TABLE notification.notification (
    id               uuid PRIMARY KEY,
    user_id          uuid        NOT NULL,
    type             text        NOT NULL,
    title            text        NOT NULL,
    body             text        NOT NULL,
    link             text,
    entity_type      text,
    entity_id        uuid,
    severity         text        NOT NULL DEFAULT 'INFO',
    is_read          boolean     NOT NULL DEFAULT false,
    read_at          timestamptz,
    source_event_id  uuid        NOT NULL,
    correlation_id   text,
    created_at       timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT ck_n_read CHECK (is_read = (read_at IS NOT NULL)),
    CONSTRAINT ck_n_title_len CHECK (length(title) <= 200),
    -- tuyến phòng thủ thứ 2 cho idempotency: 1 event → tối đa 1 thông báo / user
    CONSTRAINT uq_n_event_user UNIQUE (source_event_id, user_id)
);
-- Danh sách của tôi (mới nhất trước)
CREATE INDEX ix_n_user_created ON notification.notification (user_id, created_at DESC);
-- Đếm / lọc chưa đọc
CREATE INDEX ix_n_user_unread  ON notification.notification (user_id, created_at DESC) WHERE NOT is_read;
-- Dọn dữ liệu
CREATE INDEX ix_n_created      ON notification.notification (created_at);
```

**Seed:** `R__notification_rules_seed.sql` (repeatable) – `INSERT … ON CONFLICT (event_type) DO UPDATE` cho bảng §3.3 và template tiếng Việt:

```sql
INSERT INTO notification.notification_template(code, locale, title_template, body_template, link_template) VALUES
 ('task-assigned', 'vi', 'Cần bạn duyệt: {docLabel} {number}',
  '{submitterName} đã gửi {docLabel} {number} ({customerName}). Bước: {stepName}. Hạn xử lý: {dueAt}.',
  '/documents/{documentType}/{documentId}'),
 ('document-rejected', 'vi', '{docLabel} {number} bị từ chối',
  '{actorName} đã từ chối với nhận xét: "{comment}"', '/documents/{documentType}/{documentId}'),
 ('contract-expiring', 'vi', 'Hợp đồng {number} còn {daysLeft} ngày hết hạn',
  'Hợp đồng với {customerName} hết hạn ngày {effectiveTo}. Cân nhắc tạo phụ lục gia hạn.', '/contracts/{contractId}'),
 ('volume-locked', 'vi', 'Kỳ sản lượng {periodLabel} – {contractNumber} đã khóa',
  'Có thể lập bảng thanh toán cho kỳ này.', '/payment-sheets/new?periodId={periodId}')
ON CONFLICT (code, locale) DO UPDATE SET title_template = EXCLUDED.title_template,
  body_template = EXCLUDED.body_template, link_template = EXCLUDED.link_template, updated_at = now();
```

Template dùng placeholder `{name}` đơn giản (renderer tự viết, escape HTML, thiếu biến → để trống + log WARN). Không dùng engine template có khả năng thực thi code.

---

## 5. API

### 5.1 Endpoint

| Method | Path | Permission | Idempotency-Key | Mô tả |
|---|---|---|---|---|
| GET | `/api/v1/notifications?unread=true&type&page&size` | đã đăng nhập (chỉ của mình) | – | Danh sách phân trang |
| GET | `/api/v1/notifications/unread-count` | đã đăng nhập | – | Badge; dùng cho polling fallback |
| PATCH | `/api/v1/notifications/{id}/read` | chủ sở hữu | – (idempotent tự nhiên) | Đánh dấu đã đọc |
| POST | `/api/v1/notifications/mark-all-read` | đã đăng nhập | Không bắt buộc (idempotent tự nhiên) | Đánh dấu tất cả (tùy chọn `before` timestamp) |
| GET | `/api/v1/admin/notification-rules` | `Notification.Admin` | – | Xem rule |
| PUT | `/api/v1/admin/notification-rules/{eventType}` | `Notification.Admin` | – | Bật/tắt, đổi template, kênh |
| STOMP | `CONNECT /ws` (SockJS fallback `/ws-sockjs`) | JWT trong header `Authorization` của frame CONNECT | – | |
| STOMP | `SUBSCRIBE /user/queue/notifications` | user hiện tại | – | Nhận `NotificationDto` mới |
| STOMP | `SUBSCRIBE /user/queue/unread-count` | user hiện tại | – | Nhận `{count}` sau mỗi thay đổi |

### 5.2 Ví dụ

```http
GET /api/v1/notifications?unread=true&page=0&size=20
```
```json
{
  "items": [
    {
      "id": "0193a1…",
      "type": "TASK_ASSIGNED",
      "title": "Cần bạn duyệt: Hợp đồng HD-2026-0012",
      "body": "Nguyễn Văn KD đã gửi Hợp đồng HD-2026-0012 (Cty XYZ). Bước: Pháp chế. Hạn xử lý: 12/11/2026 10:00.",
      "link": "/documents/CONTRACT/0192e…",
      "entityType": "CONTRACT",
      "entityId": "0192e…",
      "severity": "INFO",
      "read": false,
      "createdAt": "2026-11-10T03:00:01Z"
    }
  ],
  "total": 4, "page": 0, "size": 20
}
```

```http
PATCH /api/v1/notifications/0193a1…/read   → 200 { "id": "0193a1…", "read": true, "readAt": "…" }
POST  /api/v1/notifications/mark-all-read  → 200 { "updated": 4 }
GET   /api/v1/notifications/unread-count   → 200 { "count": 0 }
```

STOMP message tới `/user/queue/notifications`: body giống một phần tử `items`.

### 5.3 Mã lỗi

| Code | HTTP | Khi nào |
|---|---|---|
| `NOT_NOT_FOUND` | 404 | Thông báo không tồn tại **hoặc không thuộc user** (không tiết lộ tồn tại) |
| `NOT_RULE_NOT_FOUND` | 404 | eventType không có rule |
| `NOT_TEMPLATE_INVALID` | 422 | Template tham chiếu placeholder không hỗ trợ |
| `AUTH_UNAUTHENTICATED` | 401 / STOMP ERROR | CONNECT không có/không hợp lệ JWT |

---

## 6. Luồng xử lý

### 6.1 Phase 2 – event → RabbitMQ → thông báo → push

```mermaid
sequenceDiagram
    participant WF as Workflow (API tx)
    participant DB as PostgreSQL
    participant EX as Externalizer/Relay (worker)
    participant MQ as RabbitMQ
    participant C as NotificationConsumer (worker)
    participant UD as UserDirectory
    participant B as STOMP broker relay
    participant FE as Browser
    WF->>DB: COMMIT (domain change + event_publication StepAssigned)
    EX->>DB: fetch incomplete publications
    EX->>MQ: publish portflow.events rk=workflow.StepAssigned (message_id=eventId, correlation_id)
    EX->>DB: mark publication completed
    MQ->>C: deliver
    C->>DB: BEGIN · INSERT inbox(eventId,'notification') ON CONFLICT DO NOTHING
    alt đã xử lý
      C-->>MQ: ack (bỏ qua)
    else mới
      C->>C: rule = StepAssigned → ASSIGNEES · render template
      C->>DB: INSERT notification × N · COMMIT
      C->>B: convertAndSendToUser(userId, /queue/notifications, dto) (sau commit)
      B-->>FE: MESSAGE
      C-->>MQ: ack
    end
```

> Push **sau commit** (`TransactionSynchronization.afterCommit`). Nếu push lỗi → bỏ qua (thông báo vẫn trong DB, FE thấy khi polling/reload).

> Khi API và worker là 2 process: worker không giữ session WebSocket. Giải pháp: dùng **RabbitMQ STOMP plugin làm broker relay** (`enableStompBrokerRelay`) – worker gửi qua `SimpMessagingTemplate` cấu hình relay, API host relay tới browser. Phương án đơn giản hơn cho đồ án: worker publish `notification.created` lên exchange `portflow.push`, API host có listener fanout → `convertAndSendToUser`. **Chọn phương án fanout** (ít cấu hình, không cần plugin STOMP).

### 6.2 Phase 1 – in-process (S2)

```mermaid
sequenceDiagram
    participant WF as Workflow tx
    participant REG as Event Publication Registry
    participant L as NotificationModuleListener
    participant DB as PostgreSQL
    WF->>REG: publishEvent(StepAssigned) (ghi event_publication trong tx)
    WF->>DB: COMMIT
    REG->>L: @ApplicationModuleListener (async, tx mới)
    L->>DB: INSERT inbox · INSERT notification · COMMIT
    L->>REG: completion được đánh dấu
    Note over REG: Nếu listener lỗi → publication incomplete → republish khi khởi động lại / job resubmit
```

### 6.3 Đăng nhập STOMP

```mermaid
sequenceDiagram
    participant FE as Browser
    participant WS as /ws endpoint
    participant I as JwtChannelInterceptor
    participant J as JwtDecoder (F01)
    FE->>WS: CONNECT (Authorization: Bearer xxx)
    WS->>I: preSend(CONNECT)
    I->>J: decode(token)
    alt hợp lệ
      J-->>I: Jwt(sub=userId)
      I->>I: accessor.setUser(UsernamePasswordAuthenticationToken(userId))
      WS-->>FE: CONNECTED
      FE->>WS: SUBSCRIBE /user/queue/notifications
    else hết hạn / sai
      I-->>FE: ERROR AUTH_UNAUTHENTICATED (đóng kết nối)
      FE->>FE: refresh token → reconnect; trong lúc đó polling unread-count 30s
    end
```

### 6.4 Lỗi consumer

| Tình huống | Xử lý |
|---|---|
| Lỗi tạm (DB timeout) | Spring AMQP retry 3 lần (1s, 4s, 16s) → DLQ `notification.events.dlq` |
| Event không có rule | Ghi log DEBUG, ack (không phải lỗi) |
| Template thiếu biến | Render rỗng chỗ thiếu, log WARN, vẫn tạo thông báo |
| User không còn active | Bỏ qua user đó |
| Message trùng | Inbox chặn → ack |
| Rule bị tắt | ack, không tạo |

DLQ có metric `notification_dlq_size`; Admin có thể replay bằng RabbitMQ UI (ngoài phạm vi API).

---

## 7. Sự kiện

### 7.1 Published
Không phát domain event (module lá). Nội bộ phase 2: `NotificationCreated` lên exchange `portflow.push` (fanout, không durable) chỉ để API host push WebSocket.

### 7.2 Consumed

| Event | Module nguồn | Trường cần thiết (ngoài `EventMetadata`) |
|---|---|---|
| `StepAssigned` | workflow | documentType, documentId, stepName, assigneeIds, dueAt, submitterId, summary |
| `DocumentApproved` / `DocumentRejected` / `RevisionRequested` | workflow | documentType, documentId, submitterId, actorId, comment, summary |
| `StepOverdue` | workflow (S5) | stepName, assigneeIds, dueAt |
| `SigningCompleted` / `SigningFailed` / `SigningPendingManualRetry` | esign | documentType, documentId, submitterId, signerIds, error |
| `ContractActivated` / `ContractExpiringSoon` | contract / scheduler | contractId, number, customerName, ownerId, departmentId, effectiveTo, daysLeft |
| `PriceListExpiringSoon` | pricing / scheduler | priceListId, code, ownerId, departmentId, validTo, daysLeft |
| `VolumePeriodLocked` / `VolumePeriodReopened` | volume | periodId, contractId, contractNumber, periodLabel, reason |
| `PaymentSheetIssued` | billing | sheetId, number, submitterId, ownerId, total |

> **Yêu cầu với các owner module nguồn:** event phải chứa `ownerId`/`submitterId`/`departmentId`/`summary`. BE6 đưa checklist này vào review MR của §5.4 master.

Routing key RabbitMQ: `<module>.<EventName>` (ví dụ `workflow.StepAssigned`). Queue `notification.events` bind các key trong bảng trên.

---

## 8. Business rules & validation

| Rule | Diễn giải | Nơi thực thi | Cách test |
|---|---|---|---|
| N-01 | Mỗi event xử lý đúng 1 lần hiệu dụng (at-least-once + idempotent) | `inbox_message` + `uq_n_event_user` | IT: gửi trùng message → 1 bản ghi |
| N-02 | Không thông báo cho người vừa thực hiện hành động | Dispatcher lọc `actorId` | Unit |
| N-03 | Chỉ user active nhận thông báo | Dispatcher + `UserDirectory.isActive` | Unit |
| N-04 | User chỉ xem/đánh dấu thông báo của mình | Query `WHERE user_id = :me`; 404 nếu khác | IT 404 |
| N-05 | Lỗi notification không ảnh hưởng nghiệp vụ (NFR-10) | Async sau commit; không có call đồng bộ từ module khác vào notification | IT: dừng RabbitMQ → duyệt vẫn 200; bật lại → thông báo đến |
| N-06 | Nhắc hạn không lặp | Scheduler (F11) dùng `reminder_sent`; notification thêm `uq_n_event_user` | Unit F11 |
| N-07 | Real-time ≤ vài giây | Poll outbox ≤ 1s, push afterCommit | Đo trên staging |
| FR-N01 | Đủ 5 loại: cần xử lý, bị từ chối, được duyệt, ký xong, sắp hết hạn | Seed rule | Checklist IT mỗi loại |

---

## 9. Đồng thời, bảo mật, hiệu năng

### 9.1 Đồng thời
- Nhiều instance worker cùng consume: RabbitMQ chia message; inbox `PRIMARY KEY (message_id, consumer)` chặn xử lý đôi khi redeliver.
- `mark-all-read` dùng một câu `UPDATE … WHERE user_id=:me AND NOT is_read AND created_at <= :before` – idempotent.

### 9.2 Bảo mật
- STOMP: `JwtChannelInterceptor` xác thực CONNECT; `/user/**` chỉ route tới principal; chặn client `SEND` vào `/queue/**` (`MessageMatcherDelegatingAuthorizationManager`: `simpDestMatchers("/app/**").denyAll()` vì không có message từ client).
- Allowed origins WebSocket dùng lại `portflow.cors.allowed-origins`.
- Nội dung thông báo không chứa dữ liệu nhạy cảm (MST, số tài khoản); chỉ số hồ sơ + tên khách hàng + link. Quyền xem chi tiết vẫn kiểm tra ở module nguồn khi user mở link.

### 9.3 Hiệu năng & retention
- `unread-count`: `SELECT count(*) … WHERE user_id=? AND NOT is_read` dùng partial index; cache không cần.
- Retention: job `NotificationCleanupJob` (worker, ShedLock, 02:00 hằng ngày) xóa `is_read AND created_at < now() - interval '90 days'` và mọi bản ghi > 365 ngày, xóa theo lô 5.000 dòng. Notification **không** phải audit → được phép xóa (audit nằm ở F10).
- Dọn `inbox_message` > 14 ngày (job của F00).

### 9.4 Kênh email (tương lai)
`channels` trong rule chứa `EMAIL` → Dispatcher gọi `NotificationChannel` thứ hai (`EmailChannel` implement interface, gửi qua SMTP/Spring Mail, bất đồng bộ, retry riêng). Interface có sẵn từ v1 để thêm kênh không sửa dispatcher:

```java
public interface NotificationChannel {
    Channel channel();
    void deliver(Notification n, UserContact contact);
}
```

---

## 10. Cấu trúc package & class chính

```
com.portflow.notification
├── api/
│   └── NotificationDto.java
├── domain/
│   ├── Notification.java, NotificationType.java, Severity.java, Channel.java
│   ├── NotificationRule.java, NotificationTemplate.java
│   └── NotificationError.java
├── application/
│   ├── NotificationDispatcher.java
│   ├── EventEnvelope.java                       (eventId, eventType, occurredAt, actorId, correlationId, payload Map)
│   ├── recipient/ RecipientResolver.java, AssigneesResolver.java, SubmitterResolver.java,
│   │              RoleResolver.java, OwnerAndSalesManagerResolver.java, SubmitterAndSignersResolver.java
│   ├── TemplateRenderer.java
│   ├── NotificationQueryService.java, NotificationCommandService.java
│   └── NotificationCleanupJob.java
├── infrastructure/
│   ├── inbound/ ModuleEventListener.java (Phase 1), RabbitEventConsumer.java (Phase 2)
│   ├── push/    StompNotificationPusher.java, PushFanoutListener.java, WebSocketConfig.java, JwtChannelInterceptor.java
│   ├── channel/ InAppChannel.java, (EmailChannel.java – future)
│   └── JpaNotificationRepository.java, JdbcRuleRepository.java
└── web/ NotificationController.java, NotificationRuleAdminController.java
```

```java
@Service
public class NotificationDispatcher {
    @Transactional
    @IdempotentConsumer(consumer = "notification")          // F00: INSERT inbox ON CONFLICT → skip
    public void handle(EventEnvelope e) {
        var rule = rules.find(e.eventType()).filter(NotificationRule::enabled).orElse(null);
        if (rule == null) return;
        Set<UUID> users = resolvers.get(rule.recipientStrategy()).resolve(e);
        users.remove(e.actorId());
        users.removeIf(u -> !userDirectory.isActive(u));
        var rendered = renderer.render(templates.get(rule.templateCode(), "vi"), e.payload());
        var saved = users.stream()
                .map(u -> Notification.create(u, rule, rendered, e, clock))
                .map(repo::save)
                .toList();
        afterCommit(() -> saved.forEach(n -> pusher.push(n.userId(), NotificationDto.of(n))));
    }
}

// Phase 1
@Component
class ModuleEventListener {
    @ApplicationModuleListener void on(StepAssigned e)     { dispatcher.handle(EventEnvelope.of(e)); }
    @ApplicationModuleListener void on(DocumentApproved e) { dispatcher.handle(EventEnvelope.of(e)); }
    // ...
}

// Phase 2 (profile worker)
@Component @Profile("worker")
class RabbitEventConsumer {
    @RabbitListener(queues = "notification.events")
    void on(Message m) { dispatcher.handle(EventEnvelope.fromAmqp(m)); }
}

public interface NotificationPusher { void push(UUID userId, NotificationDto dto); }
```

> Khi bật phase 2, tắt `ModuleEventListener` bằng `@ConditionalOnProperty(portflow.notification.transport=inprocess)` để không xử lý hai lần (inbox cũng chặn, nhưng tránh tốn tài nguyên).

---

## 11. Test plan & tiêu chí nghiệm thu

### 11.1 Unit
- Mỗi `RecipientResolver` (lọc actor, inactive, trùng).
- `TemplateRenderer`: thay biến, thiếu biến, escape `<script>`.
- Dispatcher: rule tắt, rule không có, nhiều recipient.

### 11.2 Integration (Testcontainers Postgres + RabbitMQ)
1. Phát `StepAssigned` 2 assignee → 2 notification; phát lại cùng `eventId` → vẫn 2.
2. Consumer ném lỗi 2 lần rồi thành công → 1 notification (retry).
3. Lỗi vĩnh viễn → message vào DLQ, các message khác vẫn xử lý.
4. **NFR-10:** dừng container RabbitMQ → approve hợp đồng vẫn 200; start lại → thông báo đến (event publication còn incomplete được republish).
5. API: list/unread/read/mark-all; user B đọc thông báo của A → 404.
6. STOMP (`WebSocketStompClient` trong test): CONNECT không token → ERROR; có token → nhận message sau khi phát event.
7. Cleanup job xóa đúng điều kiện.

### 11.3 Acceptance criteria
- **AC1** – Given KD submit hợp đồng, When workflow giao bước 1 cho TP KD đang online, Then TP thấy badge tăng và thông báo "Cần bạn duyệt…" trong ≤ 3 giây, không cần reload.
- **AC2** – Given Pháp chế reject với nhận xét, Then KD nhận "…bị từ chối" kèm nhận xét; Pháp chế không nhận thông báo của chính mình.
- **AC3** – Given hợp đồng còn 30 ngày hết hạn, When job nhắc hạn chạy 2 lần trong ngày, Then owner và TP KD mỗi người chỉ có 1 thông báo.
- **AC4** – Given Khai thác khóa kỳ sản lượng, Then mọi user role ACCOUNTANT active nhận thông báo có link lập bảng thanh toán.
- **AC5** – Given RabbitMQ ngừng 5 phút, Then không request nghiệp vụ nào lỗi; sau khi RabbitMQ chạy lại, mọi thông báo bị trễ được tạo đủ, không trùng.
- **AC6** – Given user có 10 thông báo chưa đọc, When mark-all-read, Then unread-count = 0 và STOMP `/user/queue/unread-count` đẩy `{count:0}`.

---

## 12. Task breakdown

| ID | Mô tả | SP | Sprint | Người | Phụ thuộc |
|---|---|---|---|---|---|
| F09-T01 | Migration + domain `Notification`, rule, template; seed rule/template | 2 | S2 | BE6 | F00 |
| F09-T02 | `NotificationDispatcher`, recipient resolvers, `TemplateRenderer` + unit test | 3 | S2 | BE6 | T01, F01 UserDirectory |
| F09-T03 | Phase 1 `ModuleEventListener` cho events workflow (M1) | 1 | S2 | BE6 | F03 events |
| F09-T04 | REST API list/unread-count/read/mark-all-read | 2 | S2 | BE6 | T01 |
| F09-T05 | Phase 2: queue binding, `RabbitEventConsumer`, retry + DLQ, inbox `@IdempotentConsumer` | 3 | S3 | BE6 (+BE1) | F00 externalization |
| F09-T06 | WebSocket/STOMP config, `JwtChannelInterceptor`, push fanout API host | 3 | S3 | BE6 | F01 JWT |
| F09-T07 | Rule cho Contract/Pricing/Volume/Signing/Billing events | 2 | S3–S4 | BE6 | F04–F08 events |
| F09-T08 | IT: trùng message, broker down/up, STOMP auth | 2 | S3 | BE6 | T05, T06 |
| F09-T09 | Admin API rule (bật/tắt, template) | 1 | S4 | BE6 | T01 |
| F09-T10 | Cleanup job retention | 1 | S5 | BE6 | F11 ShedLock |
| F09-T11 | (COULD) `EmailChannel` | 3 | S6 | BE6 | – |

Tổng MUST ≈ 20 SP.

---

## 13. Rủi ro & lưu ý triển khai

| Rủi ro / lưu ý | Biện pháp |
|---|---|
| Push WebSocket khi API và worker là 2 process | Fanout `portflow.push` (§6.1); test với 2 process trong compose |
| Event thiếu dữ liệu người nhận → phải gọi ngược module nguồn | Checklist "event tự đủ" trong review §5.4; resolver không được inject service của module khác ngoài `identity.api` |
| Thông báo trùng khi chuyển phase 1 → 2 | Inbox + `uq_n_event_user`; feature flag transport |
| Jackson 3 (Boot 4) cho STOMP message converter | Cấu hình `MappingJackson…` tương ứng Jackson 3; spike S3 |
| Token hết hạn khi socket đang mở | Không ngắt chủ động; lần reconnect sau mới kiểm; FE refresh token với **Keycloak** rồi reconnect. `JwtChannelInterceptor` dùng **cùng `JwtDecoder`** của F01 (kiểm chữ ký JWKS, `iss`, `aud=portflow-api`) |
| Bảng notification phình to | Retention 90/365 ngày; index theo `user_id` |
| Spam thông báo cho role đông người (ACCOUNTANT) | Chấp nhận ở v1; v2 thêm cấu hình `scope` theo phòng ban |
