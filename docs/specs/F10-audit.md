# F10 – Audit log & truy vết (Audit)

> **Cập nhật:** 31/12/2026 · **Nền code:** `.NET 10` (`PortFlow.Audit`) + `React 19 / TypeScript` (`src/features/audit`) · **Schema:** `audit`
> Liên kết: [F01](F01-identity-authz.md) · [F03](F03-workflow-engine.md) · [F06](F06-volume.md) · [F07](F07-billing.md) · [F08](F08-esign.md)
> Phân tích nghiệp vụ, yêu cầu và truy vết kiểm thử: [docs/ba](../ba/README.md).

> **English summary.** Every business change writes an audit entry in the same database transaction. Entries are append-only and each one stores the hash of the previous one, so an edited or deleted entry is found by a verification run. What a user can search depends on role and department. This document describes the code as it is today; section 10 lists what is not done.

## Mục lục

1. Mục tiêu và phạm vi · 2. Ba loại bản ghi · 3. Ai xem được gì · 4. Quy tắc · 5. Dữ liệu · 6. Chuỗi băm · 7. API · 8. Luồng xử lý · 9. Danh mục hành động · 10. Giới hạn hiện tại · 11. Mã nguồn và kiểm thử

---

## 1. Mục tiêu và phạm vi

- Trả lời được: **ai, lúc nào, làm gì, trên hồ sơ nào, trước và sau ra sao**.
- Nghiệp vụ thành công thì chắc chắn có bản ghi; nghiệp vụ bị hủy thì không có bản ghi.
- Lịch sử không phụ thuộc dữ liệu hiện tại: tên người thao tác được chụp lại tại thời điểm ghi.
- Phát hiện được việc sửa hoặc xóa lịch sử.

Ngoài phạm vi: log kỹ thuật tập trung, ghi nhận ai đã *xem* hồ sơ, và sự kiện đăng nhập (nằm ở Keycloak).

## 2. Ba loại bản ghi

| Loại | Nguồn | Ví dụ |
|---|---|---|
| `BUSINESS` | Module gọi `IAuditAppender`, hoặc `AuditDomainEventListener` chuyển từ sự kiện nghiệp vụ | `PERIOD_LOCKED`, `STEP_APPROVED` |
| `TECHNICAL` | `AuditSaveChangesInterceptor` của EF Core, tự chụp giá trị trước/sau của lớp có `[Audited]` | `ENTITY_UPDATE` |
| `SECURITY` | `AuthorizationDenialRecorder` khi yêu cầu bị từ chối quyền | `ATTEMPT_DENIED` |

Trường có `[AuditIgnore]` và cột `Version` không được ghi. `[AuditRoot]` gắn bản ghi con vào hồ sơ gốc, ví dụ sản lượng thuộc về kỳ, để dòng thời gian của kỳ có đủ thay đổi.

## 3. Ai xem được gì

| Vai trò | Loại hồ sơ khi tìm kiếm | Phạm vi |
|---|---|---|
| `SALES`, `OPERATIONS`, `ACCOUNTANT` | Không có quyền xem | – |
| `SALES_MANAGER` | Khách hàng, hợp đồng, phụ lục, bảng giá, dịch vụ, duyệt, ký | Người trong phòng, hồ sơ phòng tham gia hoặc sở hữu |
| `LEGAL` | Khách hàng, hợp đồng, phụ lục, duyệt, ký | Việc của chính mình và hồ sơ mình tham gia |
| `OPERATIONS_LEAD` | Kỳ, bản ghi, đợt nhập sản lượng, hợp đồng | Như trưởng phòng |
| `CHIEF_ACCOUNTANT` | Bảng thanh toán, giữ kỳ, kỳ sản lượng, duyệt, ký | Như trưởng phòng |
| `DIRECTOR` | Mọi hồ sơ nghiệp vụ, trừ `USER`, `HTTP_REQUEST`, `AuditExport`, `AUDIT_QUERY` | Toàn công ty |
| `ADMIN` | Tất cả, và được kiểm tra chuỗi băm | Toàn hệ thống |

Dòng thời gian của một hồ sơ còn đòi hỏi quyền đọc chính hồ sơ đó. Xuất CSV theo khoảng ngày áp dụng cùng giới hạn với trang tìm kiếm.

## 4. Quy tắc

| Mã | Quy tắc | Nơi thực thi |
|---|---|---|
| AUD-01 | Audit ghi trong cùng transaction với nghiệp vụ; một bên lỗi thì cả hai cùng hủy | `AuditAppender` dùng transaction hiện tại |
| AUD-02 | Không sửa, không xóa bản ghi | Trigger `trg_audit_no_update` |
| AUD-03 | Bản ghi chứa mã băm của bản ghi trước | `HashChain`, `audit_chain_head` |
| AUD-04 | Kiểm tra chuỗi chỉ ra bản ghi đầu tiên bị sửa, bị xóa ở giữa, hoặc bản ghi mới nhất đã mất | `AuditQueryService.VerifyAsync` |
| AUD-05 | Một sự kiện được gửi lại chỉ ghi một lần | `sourceEventId` |
| AUD-06 | Tên người thao tác giữ nguyên khi họ đổi tên | `actor_name_snapshot` |
| AUD-07 | Người dùng chỉ thấy nhật ký theo vai trò và phòng ban | `AuditQueryService` |
| AUD-08 | Mỗi lần xuất CSV cũng được ghi lại | Hành động `EXPORTED` |
| AUD-09 | Yêu cầu bị từ chối được ghi, tối đa một lần mỗi phút cho cùng người và cùng đường dẫn | `AuthorizationDenialRecorder` |

## 5. Dữ liệu

```mermaid
erDiagram
    AUDIT_ENTRY {
        bigint id PK
        timestamptz occurred_at PK "khóa phân vùng"
        text kind "BUSINESS, TECHNICAL, SECURITY"
        uuid actor_id "null = hệ thống"
        text actor_name_snapshot
        uuid on_behalf_of "duyệt thay"
        text entity_type
        uuid entity_id
        text root_type "hồ sơ gốc"
        uuid root_id
        text action
        text from_status
        text to_status
        text note
        text correlation_id
        jsonb before
        jsonb after
        jsonb payload
        char prev_hash
        char hash
    }
    AUDIT_CHAIN_HEAD {
        int id PK "luôn bằng 1"
        bigint last_id
        char last_hash
    }
    AUDIT_CHAIN_HEAD ||--o| AUDIT_ENTRY : "bản ghi mới nhất"
```

Bảng `audit_entry` phân vùng theo tháng (có sẵn từ 11/2026 đến 01/2027, ngoài ra vào phân vùng mặc định). DDL: `backend/db/migration/*audit*.sql`.

## 6. Chuỗi băm

```
hash = SHA-256(prev_hash + chuỗi chuẩn hóa)
chuỗi chuẩn hóa = id | occurredAt (UTC, micro giây) | kind | actorId | actorNameSnapshot | onBehalfOf
                | entityType | entityId | rootType | rootId | action | fromStatus | toStatus
                | note | correlationId | before | after | payload
```

- JSON được sắp khóa theo thứ tự cố định, vì `jsonb` không giữ thứ tự gốc.
- Thời gian cắt về micro giây trước khi băm, vì PostgreSQL chỉ lưu đến micro giây.
- Các transaction ghi audit lần lượt nhờ `pg_advisory_xact_lock`, nên chuỗi không rẽ nhánh.
- Đi theo các mắt xích không phát hiện được việc xóa bản ghi cuối. Vì vậy bước kiểm tra còn đối chiếu với `audit_chain_head`.

**Mức bảo vệ.** Chuỗi băm phát hiện việc sửa hoặc xóa từng phần. Nó không chống được người có toàn quyền trên cơ sở dữ liệu tính lại toàn bộ chuỗi, vì mã băm không dùng khóa bí mật (xem mục 10).

## 7. API

| Method | Đường dẫn | Quyền | Mô tả |
|---|---|---|---|
| GET | `/api/v1/audit/timeline?rootType&rootId&kinds&page&size` | `Audit.Read` và quyền đọc hồ sơ, hoặc `Audit.ReadAll` | Dòng thời gian một hồ sơ |
| GET | `/api/v1/audit?entityType&entityId&actorId&action&from&to&correlationId` | `Audit.Read` hoặc `Audit.ReadAll` | Tìm kiếm theo phạm vi vai trò |
| GET | `/api/v1/audit/{id}` | Như dòng thời gian | Chi tiết, có giá trị trước/sau |
| GET | `/api/v1/audit/export` | Như tìm kiếm | CSV; cần `rootType` + `rootId`, hoặc `from` + `to` |
| POST | `/api/v1/audit/verify-chain` `{from, to}` | `System.Admin` | `{valid, checkedCount, firstBrokenId, expectedHash, actualHash}` |

Không có endpoint nào tạo hoặc sửa audit từ bên ngoài. Khoảng ngày tối đa 31 ngày. CSV có BOM để Excel đọc tiếng Việt, và ô bắt đầu bằng `=`, `+`, `-`, `@` được vô hiệu hóa công thức.

| Mã lỗi | HTTP | Khi nào |
|---|---|---|
| `AUD_RANGE_INVALID` | 422 | Thiếu hoặc ngược khoảng ngày |
| `AUD_RANGE_TOO_LARGE` | 422 | Quá 31 ngày |
| `AUD_EXPORT_SCOPE_REQUIRED` | 422 | Xuất mà không chọn hồ sơ hoặc khoảng ngày |
| `SYS_FORBIDDEN`, `SYS_NOT_FOUND` | 403, 404 | Không đủ quyền với hồ sơ |

## 8. Luồng xử lý

### 8.1 Ghi

```mermaid
sequenceDiagram
    participant M as Module nghiệp vụ
    participant I as AuditSaveChangesInterceptor
    participant A as AuditAppender
    participant DB as PostgreSQL
    M->>DB: BEGIN
    M->>I: SaveChanges
    I->>A: Append(TECHNICAL, trước/sau)
    M->>A: Append(BUSINESS)
    Note over A,DB: Mỗi lần Append
    A->>DB: pg_advisory_xact_lock
    A->>DB: Bỏ qua nếu sourceEventId đã có
    A->>DB: Đọc last_hash, thêm bản ghi, cập nhật chain_head
    M->>DB: COMMIT nghiệp vụ và audit cùng lúc
```

### 8.2 Kiểm tra chuỗi

1. Lấy bản ghi trong khoảng ngày, sắp theo `id`.
2. Với mỗi bản ghi, so `prev_hash` với mã băm trước đó và tính lại `hash`. Lệch thì trả ngay `firstBrokenId`.
3. Nếu mọi mắt xích đúng, kiểm tra bản ghi mà `audit_chain_head` trỏ tới còn tồn tại. Nếu không, trả `valid = false` và không có `actualHash`.

## 9. Danh mục hành động

| Nhóm | Hành động |
|---|---|
| Khách hàng, hợp đồng | `CUSTOMER_CREATED/UPDATED/SUSPENDED/REACTIVATED`, `CONTRACT_SUBMITTED/APPROVED/ACTIVATED/CANCELLED/EXPIRED`, `ADDENDUM_SUBMITTED/APPROVED/EFFECTIVE` |
| Bảng giá | `PRICE_LIST_SUBMITTED/EFFECTIVE/SUPERSEDED/EXPIRED/REJECTED` |
| Duyệt | `STEP_ASSIGNED`, `STEP_APPROVED`, `STEP_REJECTED`, `REVISION_REQUESTED`, `DOCUMENT_APPROVED/REJECTED`, `WORKFLOW_CANCELLED` |
| Sản lượng | Xem [F06, mục 10](F06-volume.md#10-đồng-thời-và-toàn-vẹn) |
| Ký điện tử | `SIGNING_STARTED/COMPLETED/FAILED`, `SIGNING_RETRY_REQUIRED` |
| Bảo mật, kỹ thuật | `ATTEMPT_DENIED`, `ENTITY_INSERT/UPDATE/DELETE`, `EXPORTED` |

Nhãn tiếng Việt: `frontend/src/features/audit/lib/auditLabels.ts`.

## 10. Giới hạn hiện tại

- Ứng dụng dùng một tài khoản cơ sở dữ liệu duy nhất. Trigger chặn `UPDATE` và `DELETE`, nhưng không chặn `TRUNCATE` hoặc người có quyền tắt trigger.
- Mã băm không có khóa bí mật và `audit_chain_head` nằm cùng cơ sở dữ liệu, nên chưa chống được quản trị viên cơ sở dữ liệu cố ý tính lại chuỗi.
- Phân vùng chỉ có sẵn đến 01/2027; chưa có tác vụ tự tạo phân vùng mới.
- Kiểm tra chuỗi nạp toàn bộ bản ghi trong khoảng ngày vào bộ nhớ.
- Mọi transaction có audit phải xếp hàng ở khóa chung; chưa đo thời gian chờ dưới tải cao.
- Quyền `Audit.Export` đã khai báo nhưng chưa dùng; ai tìm kiếm được thì xuất được.

Đánh giá tác động và đề xuất xử lý: [phân tích khoảng trống](../ba/04-truy-vet-va-khoang-trong.md#2-phân-tích-khoảng-trống).

## 11. Mã nguồn và kiểm thử

| Phần | Vị trí |
|---|---|
| Ghi, chuỗi băm, chụp thay đổi | `backend/src/Audit/PortFlow.Audit/AuditDomain.cs` |
| Sự kiện thành bản ghi | `AuditDomainEventListener.cs` |
| Tìm kiếm, phân quyền, kiểm tra, xuất | `AuditController.cs` |
| Giao diện | `frontend/src/features/audit` |
| Unit test | `backend/tests/PortFlow.Tests/Audit/AuditDomainTests.cs`, `AuditExportAndVerifyTests.cs` |
| Test trên PostgreSQL thật | `backend/tests/PortFlow.Tests/Audit/AuditIntegrationTests.cs` |
| Test giao diện | `frontend/src/features/audit/VerifyDrawer.test.tsx` |
