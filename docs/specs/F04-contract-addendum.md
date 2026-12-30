# F04 – Contract & Addendum (Hợp đồng & Phụ lục)

> **Cập nhật:** 24/12/2026 · **Nền code hiện tại:** `.NET 10` (`PortFlow.Contract`, `PortFlow.Contract.Api`) + `React 19 / TypeScript` (`src/features/contracts`) · **Schema DB:** `contract`
> Tham chiếu: [F01](F01-identity-authz.md) · [F02](F02-customer.md) · [F03](F03-workflow-engine.md) · [F08](F08-esign.md) · [F11](F11-scheduler.md)

> **Cập nhật triển khai thực tế (24/12/2026 — đồng bộ code .NET 10 & React 19):**
> - **Ghi chú theo điều khoản trực tiếp trên PDF (`ContractReviewNoteController`):** Hỗ trợ `GET/POST /api/v1/contracts/{id}/review-notes`, `PATCH .../review-notes/{noteId}/resolve` (và tương ứng cho `addenda`) gắn với `InlinePdfReviewPanel.tsx` trên màn Duyệt (`/review/...`) và Chi tiết hợp đồng. Pháp chế (`LEGAL`) ghim góp ý trực tiếp theo vị trí điều khoản, gửi Yêu cầu sửa; NV Kinh doanh sửa hồ sơ (nút `Sửa hồ sơ` trên trang Duyệt nhảy thẳng tới `/contracts/:id/edit`), đánh dấu `Đã sửa` và trình lại vòng 2.
> - **Hỗ trợ ký điện tử cho cả Hợp đồng & Phụ lục (§4.10):** `AddendumController.EffectiveRequiresESign` đọc cờ `requiresESign` chụp tại thời điểm trình; cả `CONTRACT` và `ADDENDUM` đều tích hợp `ISignableDocumentHandler` (`ContractSigningHandler`, `AddendumSigningHandler`). Endpoint `POST /api/v1/contracts/{id}/send-esign` (và phụ lục) kiểm soát quyền **`DIRECTOR`** và bắt buộc header `X-Signing-Otp-Challenge`.
> - **PDF chuẩn văn thư & Mộc tròn đỏ (`PdfDocumentWriter.cs` + `PdfDocuments.cs`):** Sử dụng PDFsharp/MigraDoc kèm font Unicode đóng gói sẵn (đủ dấu tiếng Việt), bố cục trắng–đen 2 cột chuẩn văn thư; nhúng tọa độ `SIG_POS` để E-Sign Simulator đóng khung chữ ký Ban Giám đốc + mộc tròn đỏ công ty gọn gàng, không đè chữ.
> - **Giao diện Review & Chi tiết:** Màn hình Duyệt sử dụng bố cục 3 hàng đồng chiều cao (`DocumentSummaryCard` + `WorkflowProgressCard` | `InlinePdfReviewPanel` + `SigningStatusSideCard` cố định | `HistoryTimeline` tràn ngang). Thông báo trạng thái `Đã duyệt`/`Đã áp dụng` hiển thị dạng toast nổi `1,5s`, và sau khi `SIGNED` khung PDF tự động tải bản đã ký.
> - *(Các mục chi tiết bên dưới giữ lại làm đặc tả nghiệp vụ & mô hình dữ liệu gốc; lưu ý tên package Java `com.portflow.contract` trong tài liệu gốc tương ứng với `PortFlow.Contract` trên .NET 10.)*

<!-- GLOSSARY:BEGIN -->
> 📖 **Chú thích mã ký hiệu.** `FR` = yêu cầu chức năng · `NFR` = yêu cầu phi chức năng · `CTR` = quy tắc Hợp đồng · `PRC` = quy tắc Bảng giá · `PAY` = quy tắc Bảng thanh toán · `APR` = quy tắc Phê duyệt · `QĐ` = quyết định thiết kế · `Q` = câu hỏi mở.

<details>
<summary>Các mã dùng trong file này (26)</summary>

| Mã | Ý nghĩa |
|---|---|
| `CTR-01` | Chỉ sửa được hợp đồng khi đang Nháp hoặc Yêu cầu sửa. |
| `CTR-02` | Trước khi gửi duyệt phải kiểm tra: khách hàng còn hoạt động, ngày bắt đầu ≤ ngày kết thúc, có tệp đính kèm hoặc đủ nội dung bắt buộc. |
| `CTR-03` | Không ai được tự đặt hợp đồng thành "Đã duyệt"; chỉ quy trình duyệt mới làm được. |
| `CTR-04` | Hợp đồng bị từ chối là kết thúc; muốn làm lại phải nhân bản thành hợp đồng mới. |
| `CTR-05` | Hệ thống tự chuyển Đã duyệt → Đang hiệu lực khi tới ngày, và → Hết hạn khi quá ngày. |
| `CTR-06` | Không xóa hợp đồng đã ra khỏi trạng thái Nháp; chỉ hủy (có lý do) hoặc để hết hạn. |
| `CTR-07` | Hợp đồng đã duyệt/đang hiệu lực thì khóa các điều khoản quan trọng (giá trị, thời hạn, thanh toán); muốn đổi thì tạo phụ lục. |
| `CTR-X1` | (nhóm bổ sung) Chỉ được gia hạn khi hợp đồng còn ≤ 90 ngày hoặc mới hết hạn ≤ 30 ngày. |
| `PAY-01` | Chỉ lập bảng thanh toán khi hợp đồng đang hiệu lực và có bảng giá hiệu lực trong kỳ. Giá đổi giữa kỳ thì tách thành 2 dòng. |
| `PAY-04` | Không cho gửi duyệt nếu tổng tiền âm hoặc thiếu dòng dịch vụ bắt buộc. |
| `FR-A01` | Phụ lục thay đổi đơn giá, thời hạn, điều khoản, thêm dịch vụ |
| `FR-A02` | Phụ lục có quy trình duyệt riêng |
| `FR-A03` | Sau ngày hiệu lực của phụ lục thì nghiệp vụ dùng thông tin mới |
| `FR-C03` | Mã số thuế không trùng; khách tạm ngưng không tạo hợp đồng mới |
| `FR-K01` | Tạo hợp đồng (khách hàng, hiệu lực, giá trị, điều khoản, tệp) |
| `FR-K02` | Chỉ sửa khi Nháp / Yêu cầu sửa |
| `FR-K03` | Gửi duyệt; xem ai đang xử lý và lịch sử |
| `FR-K04` | Gia hạn, hủy, tạo phụ lục |
| `FR-K05` | Tự động chuyển Đang hiệu lực / Hết hạn |
| `FR-K06` | Lưu phiên bản, so sánh "đã sửa gì" |
| `NFR-01` | Toàn vẹn dữ liệu – Hồ sơ không bao giờ nhảy sang trạng thái "không hợp lệ" |
| `QĐ-01` | Trạng thái ký tách riêng khỏi trạng thái duyệt của hồ sơ |
| `QĐ-02` | Làm một ứng dụng chia module (modular monolith) thay vì nhiều microservice |
| `QĐ-03` | Workflow không biết hồ sơ là loại gì; mọi loại hồ sơ "cắm" vào cùng một cách |
| `Q3` | Phụ lục có cần ký điện tử không (mặc định: Tùy cấu hình loại hồ sơ) |
| `Q7` | Hợp đồng có ký điện tử không (mặc định: Tùy cấu hình loại hồ sơ) |

</details>
<!-- GLOSSARY:END -->




---

## 1. Tổng quan

### 1.1 Mục tiêu
Quản lý vòng đời hợp đồng và phụ lục từ soạn thảo → trình duyệt (qua Workflow engine) → (ký) → hiệu lực → hết hạn/hủy; là **hồ sơ đầu tiên cắm vào workflow**, dùng để kiểm chứng SPI `ApprovableDocumentHandler` (Master §5.2). Cung cấp `ContractQuery` – "điều khoản hiệu lực tại ngày D" – cho Pricing, Volume, Billing.

### 1.2 Yêu cầu đáp ứng

| Mã | Nội dung | Ưu tiên | Sprint |
|---|---|---|---|
| FR-K01 | Tạo HĐ: KH, hiệu lực từ–đến, giá trị, điều khoản thanh toán/dịch vụ, tệp đính kèm | MUST | S1–S2 |
| FR-K02 / CTR-01 | Chỉ sửa khi DRAFT / REVISION_REQUESTED | MUST | S1 |
| FR-K03 | Gửi duyệt; xem người đang xử lý + lịch sử | MUST | S2 |
| FR-K04 | Gia hạn, hủy, tạo phụ lục | MUST | S2–S3 |
| FR-K05 / CTR-05 | Approved→Active theo ngày; Active→Expired | MUST | S3 (job ở F11) |
| FR-K06 | Version snapshot mỗi lần gửi lại, so sánh diff | SHOULD | S4 |
| FR-A01..A03 | Phụ lục gắn HĐ, workflow riêng, áp dụng theo ngày hiệu lực | MUST | S3–S4 |
| CTR-02..07, CTR-X1 | Xem §8 | MUST | S1–S3 |
| NFR-01 | Không chuyển trạng thái ngoài bảng | MUST | S1 |

### 1.3 Ngoài phạm vi
- Soạn thảo nội dung HĐ dạng rich-text/template Word (chỉ lưu điều khoản dạng text + tệp đính kèm).
- Chữ ký số có giá trị pháp lý (F08 chỉ mô phỏng).
- Đơn giá chi tiết: nằm ở F05 Pricing; HĐ chỉ khai báo **danh mục dịch vụ** áp dụng.

---

## 2. Phụ thuộc

| Hướng | Module | Nội dung |
|---|---|---|
| Cần | F00 | shared kernel, `AttachmentService` (MinIO + SHA-256), idempotency, event registry |
| Cần | F01 | `CurrentUser`, permission `Contract.*`, `DocumentTypeQuery` (requiresESign, submitRules) |
| Cần | F02 | `CustomerQuery.isActive/getSummary`; event `CustomerSuspended` |
| Cần | F03 | `WorkflowService.start/resubmit/progressOf/cancel`; gọi ngược `ApprovableDocumentHandler` |
| Cần | F05 | `ServiceCatalogQuery` (kiểm mã dịch vụ khi khai báo `contract_service`) |
| Cần (S4) | F08 | gọi ngược `SignableDocumentHandler` khi HĐ cần ký |
| Cung cấp | F05, F06, F07, F12, F02 | `ContractQuery` |
| Cung cấp | F08 | `DocumentRenderer` cho `CONTRACT`, `ADDENDUM` |
| Cung cấp | F11 | `ContractLifecycleService` (activateDue, expireDue, findExpiringSoon, applyDueAddenda) |
| Cung cấp | F05, F09, F10 | events §7 |

```mermaid
flowchart LR
    CUS[F02 Customer] -- CustomerQuery --> CON[F04 Contract & Addendum]
    ID[F01 Identity] -- DocumentTypeQuery --> CON
    CAT[F05 Catalog] -- ServiceCatalogQuery --> CON
    CON -- WorkflowService.start --> WF[F03 Workflow]
    WF -- ApprovableDocumentHandler --> CON
    CON -- DocumentRenderer --> SIG[F08 E-Sign]
    SIG -- SignableDocumentHandler --> CON
    SCH[F11 Scheduler] -- ContractLifecycleService --> CON
    CON -- ContractQuery --> PRC[F05 Pricing] & VOL[F06 Volume] & BIL[F07 Billing]
    CON -. AddendumEffective .-> PRC
    CON -. events .-> NOTI[F09] & AUD[F10]
```

---

## 3. Thiết kế domain

### 3.1 Class diagram

```mermaid
classDiagram
    class Contract {
        <<AggregateRoot>>
        +UUID id
        +ContractNumber number
        +UUID customerId
        +String title
        +DateRange effective
        +Money value
        +PaymentTerms paymentTerms
        +String serviceTerms
        +List~ContractService~ services
        +ContractStatus status
        +int revision
        +boolean requiresESign
        +SigningState signingState
        +UUID supersedesContractId
        +UUID ownerDepartmentId
        +UUID submitterId
        +String cancelReason
        +createDraft(cmd, number)$ Contract
        +update(cmd)
        +submit(validator, actor)
        ~markUnderReview()
        ~markApproved(clock)
        ~markRejected(comment)
        ~markRevisionRequested(comment)
        +activate(clock)
        +expire(clock)
        +cancel(reason, actor)
        +cloneAsNewDraft(number) Contract
        +ensureCanAddAddendum(type, clock, policy)
        ~applyAddendum(addendum)
        +contextVars() Map
    }
    class ContractService {
        <<entity>>
        +String serviceCode
        +boolean mandatory
    }
    class PaymentTerms {
        <<value object>>
        +int paymentDays
        +String method
        +String note
    }
    class ContractStatus {
        <<enumeration>>
        DRAFT
        SUBMITTED
        UNDER_REVIEW
        REVISION_REQUESTED
        APPROVED
        ACTIVE
        EXPIRED
        REJECTED
        CANCELLED
    }
    class SigningState {
        <<enumeration>>
        NOT_REQUIRED
        PENDING
        IN_PROGRESS
        SIGNED
        FAILED
    }

    class Addendum {
        <<AggregateRoot>>
        +UUID id
        +UUID contractId
        +String number
        +AddendumType type
        +LocalDate effectiveFrom
        +AddendumChanges changes
        +AddendumStatus status
        +int revision
        +createDraft(contract, type, changes, policy, clock)$ Addendum
        +update(changes)
        +submit(actor)
        ~markApproved()
        ~markRejected()
        ~markRevisionRequested()
        ~markApplied()
        +cancel(reason)
    }
    class AddendumType {
        <<enumeration>>
        PRICE_CHANGE
        EXTENSION
        PAYMENT_TERMS
        SERVICE_ADDITION
    }
    class AddendumChanges {
        <<sealed interface>>
    }
    class PriceChange {
        +List~PriceLine~ lines
    }
    class Extension {
        +LocalDate newEffectiveTo
    }
    class PaymentTermsChange {
        +PaymentTerms newTerms
    }
    class ServiceAddition {
        +List~ContractService~ services
    }

    class ContractVersion {
        <<entity>>
        +int revision
        +JsonNode snapshot
        +Instant submittedAt
        +UUID submittedBy
    }
    class ContractTerms {
        <<read model>>
        +LocalDate validFrom
        +LocalDate effectiveTo
        +PaymentTerms paymentTerms
        +List services
        +UUID sourceAddendumId
    }
    class ContractSubmitValidator {
        <<domain service>>
        +validate(contract, docTypeRules, customerActive, attachmentCount)
    }
    class ExtensionPolicy {
        <<value object>>
        +int maxDaysBeforeExpiry = 90
        +int maxDaysAfterExpiry = 30
    }

    Contract *-- "1..*" ContractService
    Contract *-- PaymentTerms
    Contract --> ContractStatus
    Contract --> SigningState
    Contract "1" --> "*" ContractVersion : snapshots
    Contract "1" --> "*" ContractTerms : effective-dated
    Addendum ..> Contract : contractId
    Addendum --> AddendumType
    Addendum *-- AddendumChanges
    AddendumChanges <|.. PriceChange
    AddendumChanges <|.. Extension
    AddendumChanges <|.. PaymentTermsChange
    AddendumChanges <|.. ServiceAddition
```

> `~` = package-private: `markApproved()` chỉ gọi được từ `ContractApprovalHandler` trong cùng package `contract.application` → **CTR-03**: không API nào đặt APPROVED trực tiếp. (Đặt aggregate và handler trong cùng package `com.portflow.contract.domain` hoặc dùng method `approveFromWorkflow(WorkflowApprovalToken)` với token chỉ F03 tạo được – BE4 chọn cách 1, ArchUnit kiểm tra không ai ngoài handler gọi.)

### 3.2 Máy trạng thái hợp đồng

```mermaid
stateDiagram-v2
    [*] --> DRAFT
    DRAFT --> SUBMITTED: submit (CTR-02)
    DRAFT --> CANCELLED: cancel
    SUBMITTED --> UNDER_REVIEW: bước đầu nhận (onStepStarted)
    SUBMITTED --> CANCELLED: cancel (rút hồ sơ)
    UNDER_REVIEW --> APPROVED: bước cuối approve (CTR-03)
    UNDER_REVIEW --> REJECTED: reject, OnReject=Terminate
    UNDER_REVIEW --> REVISION_REQUESTED: request revision / reject BackToSubmitter
    UNDER_REVIEW --> CANCELLED: cancel (rút hồ sơ)
    REVISION_REQUESTED --> SUBMITTED: resubmit (tạo ContractVersion)
    REVISION_REQUESTED --> CANCELLED: cancel
    APPROVED --> ACTIVE: đến ngày hiệu lực VÀ (không cần ký HOẶC đã ký) (CTR-05, Q7)
    ACTIVE --> EXPIRED: effective_to < today
    ACTIVE --> CANCELLED: cancel có lý do (CTR-06)
    ACTIVE --> ACTIVE: áp dụng phụ lục
    EXPIRED --> ACTIVE: áp dụng phụ lục EXTENSION (CTR-X1, ≤30 ngày)
    REJECTED --> [*]
    EXPIRED --> [*]
    CANCELLED --> [*]
    note right of REJECTED: Kết thúc. Làm lại = cloneAsNewDraft (CTR-04)
```

| Từ | Đến | Trigger | Guard | Side effect |
|---|---|---|---|---|
| DRAFT | SUBMITTED | `POST /submit` | CTR-02 validator; KH Active | snapshot `contract_version`; `WorkflowService.start` |
| SUBMITTED | UNDER_REVIEW | `onStepStarted(order=1)` | – | – |
| UNDER_REVIEW | UNDER_REVIEW | `onStepStarted(order>1)` | – | – (bước hiện tại đọc từ workflow) |
| UNDER_REVIEW | APPROVED | `onApproved` | chỉ từ workflow | `approved_at`; nếu `requiresESign` → `signingState=PENDING`; nếu không cần ký và `effective.from ≤ today` → `activate()` cùng tx |
| UNDER_REVIEW | REJECTED | `onRejected` | – | – |
| UNDER_REVIEW | REVISION_REQUESTED | `onRevisionRequested` | – | – |
| REVISION_REQUESTED | SUBMITTED | `POST /submit` | CTR-02 | revision+1, snapshot, `WorkflowService.resubmit` |
| DRAFT/SUBMITTED/UNDER_REVIEW/REVISION_REQUESTED | CANCELLED | `POST /cancel` | owner/submitter; nếu có workflow → `WorkflowService.cancel` | – |
| APPROVED | ACTIVE | job F11 / `onApproved` / `onSigned` | `effective.from ≤ today` ∧ (`!requiresESign` ∨ `signingState=SIGNED`) | `ContractActivated` |
| ACTIVE | EXPIRED | job F11 | `effective.to < today` | `ContractExpired` |
| ACTIVE | CANCELLED | `POST /cancel` | permission `Contract.CancelActive`, reason ≥ 10 ký tự | `ContractCancelled` |
| EXPIRED | ACTIVE | áp dụng Extension | addendum đã Approved, `today − effective.to ≤ 30` | `ContractActivated(reason=EXTENSION)` |

**Ghi chú mở rộng so với thiết kế gốc:** chuyển `EXPIRED → ACTIVE` không có trong sơ đồ 1.7 nhưng là hệ quả bắt buộc của CTR-X1 ("đã Expired ≤ 30 ngày vẫn được gia hạn"). Ghi rõ khi bảo vệ.

### 3.3 Quyết định Q7 – Hợp đồng có ký điện tử thì trạng thái thế nào?

| Phương án | Mô tả | Đánh giá |
|---|---|---|
| A | Thêm `SIGNING/SIGNED` vào máy trạng thái HĐ | Phình máy trạng thái, trái QĐ-01 |
| **B (mặc định)** | Máy trạng thái HĐ giữ nguyên; tiến trình ký lưu ở `SigningSession` (F08); HĐ chỉ có cột phụ `signing_state` (denormalized để query/UI). APPROVED chỉ chuyển ACTIVE khi `signing_state = SIGNED` nếu `DocumentType(CONTRACT).requiresESign = true` | Đúng QĐ-01; HĐ "Approved nhưng chưa ký" vẫn hiển thị rõ |

Mặc định cấu hình seed: `CONTRACT.requiresESign = true`, `ADDENDUM.requiresESign = false` (Q3). Nếu giảng viên trả lời "HĐ không cần ký" → chỉ đổi cấu hình, không đổi code.

### 3.4 Máy trạng thái phụ lục

Cùng tập trạng thái với HĐ đến APPROVED (thiết kế gốc §1.7), sau đó:

```mermaid
stateDiagram-v2
    [*] --> DRAFT
    DRAFT --> SUBMITTED: submit
    DRAFT --> CANCELLED: cancel
    SUBMITTED --> UNDER_REVIEW: bước đầu nhận
    UNDER_REVIEW --> APPROVED: bước cuối approve
    UNDER_REVIEW --> REJECTED: reject Terminate
    UNDER_REVIEW --> REVISION_REQUESTED: revision
    REVISION_REQUESTED --> SUBMITTED: resubmit
    REVISION_REQUESTED --> CANCELLED: cancel
    APPROVED --> APPLIED: effectiveFrom ≤ today (áp vào HĐ)
    APPROVED --> CANCELLED: HĐ bị hủy trước ngày hiệu lực
    APPLIED --> [*]
    REJECTED --> [*]
    CANCELLED --> [*]
```

`APPLIED` = trạng thái "ACTIVE" của phụ lục (đã có hiệu lực, đã áp vào điều khoản HĐ). Phụ lục không có Expired.

### 3.5 Loại phụ lục và schema `changes`

| Type | `changes` JSON | Áp dụng khi APPLIED | Guard tạo |
|---|---|---|---|
| `PRICE_CHANGE` | `{"lines":[{"serviceCode":"CONT20_HANDLING","unitPrice":1250000,"currency":"VND"}]}` | Phát `AddendumEffective` → F05 tạo PriceList version mới scope=CONTRACT, `valid_from = effectiveFrom`, `source_addendum_id` (F05 xử lý, không qua workflow bảng giá vì đã duyệt ở phụ lục) | HĐ ACTIVE/APPROVED; serviceCode thuộc `contract_service` |
| `EXTENSION` | `{"newEffectiveTo":"2027-12-31"}` | Thêm dòng `contract_terms` mới; cập nhật `contract.effective_to`; nếu HĐ EXPIRED → ACTIVE | **CTR-X1**; `newEffectiveTo > effective_to` |
| `PAYMENT_TERMS` | `{"paymentDays":45,"method":"BANK_TRANSFER","note":"..."}` | Thêm dòng `contract_terms` với điều khoản mới từ `effectiveFrom` | HĐ ACTIVE/APPROVED |
| `SERVICE_ADDITION` | `{"services":[{"serviceCode":"REEFER_PLUGIN","mandatory":false}]}` | Thêm vào `contract_service` với `valid_from = effectiveFrom` | serviceCode tồn tại trong catalog, chưa có trong HĐ |

JSON được validate bằng `sealed interface AddendumChanges` + Jackson polymorphic (`@JsonTypeInfo(use = NAME, property = "type")`), lưu JSONB.

**Effective-dated (FR-A03):** điều khoản HĐ không bị ghi đè mà sinh **dòng mới** trong `contract.contract_terms` (valid_from). `ContractQuery.getTermsAt(contractId, date)` trả dòng có `valid_from ≤ date` lớn nhất → nghiệp vụ phát sinh sau ngày hiệu lực dùng điều khoản mới, trước đó dùng điều khoản cũ.

---

## 4. Mô hình dữ liệu

```mermaid
erDiagram
    CONTRACT ||--|{ CONTRACT_SERVICE : includes
    CONTRACT ||--o{ CONTRACT_VERSION : "snapshot per submit"
    CONTRACT ||--|{ CONTRACT_TERMS : "effective-dated"
    CONTRACT ||--o{ ADDENDUM : has
    ADDENDUM ||--o| CONTRACT_TERMS : produces
    CONTRACT ||--o| CONTRACT : supersedes
    CONTRACT {
        uuid id PK
        text number UK
        uuid customer_id
        text title
        date effective_from
        date effective_to
        numeric value
        text currency
        text status
        int revision
        boolean requires_esign
        text signing_state
        uuid supersedes_contract_id FK
        uuid owner_department_id
        uuid submitter_id
    }
    CONTRACT_SERVICE {
        uuid id PK
        uuid contract_id FK
        text service_code
        boolean mandatory
        date valid_from
        uuid source_addendum_id
    }
    CONTRACT_TERMS {
        uuid id PK
        uuid contract_id FK
        date valid_from
        date effective_to
        int payment_days
        text payment_method
        text service_terms
        uuid source_addendum_id FK
    }
    CONTRACT_VERSION {
        uuid id PK
        uuid contract_id FK
        int revision
        jsonb snapshot
        timestamptz submitted_at
        uuid submitted_by
    }
    ADDENDUM {
        uuid id PK
        uuid contract_id FK
        text number UK
        text type
        date effective_from
        jsonb changes
        text status
        int revision
    }
    NUMBER_SEQUENCE {
        text kind PK
        int year PK
        int last_value
    }
```

**File:** `V2026_10_20_0900__contract_init.sql` (S1) và `V2026_11_16_0900__contract_addendum.sql` (S3). Gộp dưới đây:

```sql
CREATE SCHEMA IF NOT EXISTS contract;

-- Sinh số HĐ: HD-2026-0001; số phụ lục: <số HĐ>/PL-01
CREATE TABLE contract.number_sequence (
    kind        text NOT NULL,          -- 'CONTRACT'
    year        int  NOT NULL,
    last_value  int  NOT NULL DEFAULT 0,
    PRIMARY KEY (kind, year)
);

CREATE TABLE contract.contract (
    id                      uuid PRIMARY KEY,
    number                  text          NOT NULL,
    customer_id             uuid          NOT NULL,          -- logic ref customer.customer
    title                   text          NOT NULL,
    effective_from          date          NOT NULL,
    effective_to            date          NOT NULL,
    value                   numeric(18,2) NOT NULL,
    currency                char(3)       NOT NULL DEFAULT 'VND',
    payment_days            int           NOT NULL,
    payment_method          text          NOT NULL,
    payment_note            text,
    service_terms           text,
    status                  text          NOT NULL DEFAULT 'DRAFT',
    revision                int           NOT NULL DEFAULT 0,
    requires_esign          boolean       NOT NULL,
    signing_state           text          NOT NULL DEFAULT 'NOT_REQUIRED',
    supersedes_contract_id  uuid          REFERENCES contract.contract(id),
    owner_department_id     uuid          NOT NULL,
    submitter_id            uuid,
    approved_at             timestamptz,
    activated_at            timestamptz,
    cancel_reason           text,
    created_at              timestamptz   NOT NULL DEFAULT now(),
    created_by              uuid          NOT NULL,
    updated_at              timestamptz   NOT NULL DEFAULT now(),
    updated_by              uuid          NOT NULL,
    version                 bigint        NOT NULL DEFAULT 0,
    CONSTRAINT uq_contract_number UNIQUE (number),
    CONSTRAINT ck_contract_dates  CHECK (effective_from <= effective_to),          -- CTR-02
    CONSTRAINT ck_contract_value  CHECK (value >= 0),
    CONSTRAINT ck_contract_pay    CHECK (payment_days BETWEEN 0 AND 365),
    CONSTRAINT ck_contract_status CHECK (status IN ('DRAFT','SUBMITTED','UNDER_REVIEW','REVISION_REQUESTED',
                                                    'APPROVED','ACTIVE','EXPIRED','REJECTED','CANCELLED')),
    CONSTRAINT ck_signing_state   CHECK (signing_state IN ('NOT_REQUIRED','PENDING','IN_PROGRESS','SIGNED','FAILED')),
    CONSTRAINT ck_cancel_reason   CHECK (status <> 'CANCELLED' OR cancel_reason IS NOT NULL),
    CONSTRAINT ck_not_self_supersede CHECK (supersedes_contract_id IS NULL OR supersedes_contract_id <> id)
);
CREATE INDEX ix_contract_customer      ON contract.contract (customer_id, status);
CREATE INDEX ix_contract_dept_status   ON contract.contract (owner_department_id, status, updated_at DESC);
-- Job F11: tìm nhanh hồ sơ đến hạn
CREATE INDEX ix_contract_due_activate  ON contract.contract (effective_from) WHERE status = 'APPROVED';
CREATE INDEX ix_contract_due_expire    ON contract.contract (effective_to)   WHERE status = 'ACTIVE';

CREATE TABLE contract.contract_service (
    id                  uuid PRIMARY KEY,
    contract_id         uuid    NOT NULL REFERENCES contract.contract(id) ON DELETE CASCADE,
    service_code        text    NOT NULL,           -- logic ref pricing.service_catalog.code
    mandatory           boolean NOT NULL DEFAULT false,
    valid_from          date,                       -- null = từ đầu HĐ; set khi SERVICE_ADDITION
    source_addendum_id  uuid,
    CONSTRAINT uq_contract_service UNIQUE (contract_id, service_code)
);

-- Điều khoản theo thời điểm (FR-A03). Dòng gốc tạo khi HĐ Approved; mỗi phụ lục APPLIED thêm 1 dòng.
CREATE TABLE contract.contract_terms (
    id                  uuid PRIMARY KEY,
    contract_id         uuid    NOT NULL REFERENCES contract.contract(id),
    valid_from          date    NOT NULL,
    effective_to        date    NOT NULL,
    payment_days        int     NOT NULL,
    payment_method      text    NOT NULL,
    payment_note        text,
    service_terms       text,
    source_addendum_id  uuid,
    created_at          timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT uq_contract_terms_from UNIQUE (contract_id, valid_from, source_addendum_id)
);
CREATE INDEX ix_contract_terms_lookup ON contract.contract_terms (contract_id, valid_from DESC);

-- Snapshot mỗi lần submit (FR-K06)
CREATE TABLE contract.contract_version (
    id            uuid PRIMARY KEY,
    contract_id   uuid        NOT NULL REFERENCES contract.contract(id),
    revision      int         NOT NULL,
    snapshot      jsonb       NOT NULL,
    submitted_at  timestamptz NOT NULL,
    submitted_by  uuid        NOT NULL,
    CONSTRAINT uq_contract_version UNIQUE (contract_id, revision)
);

CREATE TABLE contract.addendum (
    id              uuid PRIMARY KEY,
    contract_id     uuid        NOT NULL REFERENCES contract.contract(id),
    number          text        NOT NULL,
    seq             int         NOT NULL,
    type            text        NOT NULL,
    effective_from  date        NOT NULL,
    changes         jsonb       NOT NULL,
    status          text        NOT NULL DEFAULT 'DRAFT',
    revision        int         NOT NULL DEFAULT 0,
    submitter_id    uuid,
    applied_at      timestamptz,
    cancel_reason   text,
    created_at      timestamptz NOT NULL DEFAULT now(),
    created_by      uuid        NOT NULL,
    updated_at      timestamptz NOT NULL DEFAULT now(),
    updated_by      uuid        NOT NULL,
    version         bigint      NOT NULL DEFAULT 0,
    CONSTRAINT uq_addendum_number UNIQUE (number),
    CONSTRAINT uq_addendum_seq    UNIQUE (contract_id, seq),
    CONSTRAINT ck_addendum_type   CHECK (type IN ('PRICE_CHANGE','EXTENSION','PAYMENT_TERMS','SERVICE_ADDITION')),
    CONSTRAINT ck_addendum_status CHECK (status IN ('DRAFT','SUBMITTED','UNDER_REVIEW','REVISION_REQUESTED',
                                                    'APPROVED','APPLIED','REJECTED','CANCELLED')),
    CONSTRAINT ck_addendum_changes CHECK (jsonb_typeof(changes) = 'object')
);
-- Không cho 2 phụ lục EXTENSION đang chờ/đã duyệt nhưng chưa áp dụng cho cùng HĐ
CREATE UNIQUE INDEX uq_addendum_pending_extension ON contract.addendum (contract_id)
    WHERE type = 'EXTENSION' AND status IN ('SUBMITTED','UNDER_REVIEW','REVISION_REQUESTED','APPROVED');
CREATE INDEX ix_addendum_due ON contract.addendum (effective_from) WHERE status = 'APPROVED';
```

Sinh số HĐ (gap-free trong năm, an toàn đồng thời):
```sql
INSERT INTO contract.number_sequence(kind, year, last_value) VALUES ('CONTRACT', :year, 1)
ON CONFLICT (kind, year) DO UPDATE SET last_value = contract.number_sequence.last_value + 1
RETURNING last_value;     -- → 'HD-' || year || '-' || lpad(last_value::text, 4, '0')
```
Số phụ lục: `SELECT coalesce(max(seq),0)+1 FROM contract.addendum WHERE contract_id=:id` dưới `SELECT ... FOR UPDATE` trên dòng contract → `HD-2026-0007/PL-02`.

Tệp đính kèm dùng bảng chung `shared.attachment` (F00) với `entity_type IN ('CONTRACT','ADDENDUM')`.

---

## 5. API

### 5.1 Endpoint hợp đồng

| Method | Path | Permission | Idem-Key | Mô tả |
|---|---|---|---|---|
| GET | `/api/v1/contracts?customerId=&status=&q=&expiringWithinDays=&page=&size=` | `Contract.Read` (scope phòng) | – | Danh sách (kèm bước hiện tại & người giữ từ `WorkflowService.progressOf`, batch) |
| POST | `/api/v1/contracts` | `Contract.Create` | ✔ | Tạo nháp |
| GET | `/api/v1/contracts/{id}` | `Contract.Read` | – | Chi tiết + `allowedActions[]` + progress |
| PUT | `/api/v1/contracts/{id}` | `Contract.Update` + owner | `If-Match` | Sửa (CTR-01) |
| DELETE | `/api/v1/contracts/{id}` | `Contract.Create` + owner | – | Chỉ DRAFT chưa từng submit (CTR-06) |
| POST | `/api/v1/contracts/{id}/submit` | `Contract.Submit` + owner | ✔ | Gửi duyệt / gửi lại |
| POST | `/api/v1/contracts/{id}/cancel` | `Contract.Cancel` (ACTIVE: `Contract.CancelActive`) | ✔ | Hủy, body `{reason}` |
| POST | `/api/v1/contracts/{id}/clone` | `Contract.Create` | ✔ | CTR-04: chỉ từ REJECTED (cho phép thêm từ EXPIRED/CANCELLED để "tái ký") |
| GET | `/api/v1/contracts/{id}/history` | `Contract.Read` | – | Timeline: workflow steps (F03) + audit (F10) |
| GET | `/api/v1/contracts/{id}/versions` | `Contract.Read` | – | Danh sách revision (FR-K06) |
| GET | `/api/v1/contracts/{id}/versions/diff?from=1&to=2` | `Contract.Read` | – | Diff từng field |
| GET | `/api/v1/contracts/{id}/terms?at=2026-11-20` | `Contract.Read` | – | Điều khoản hiệu lực tại ngày |
| POST | `/api/v1/contracts/{id}/attachments` (multipart) | `Contract.Update` + owner | – | Chỉ DRAFT/REVISION_REQUESTED |
| GET | `/api/v1/contracts/{id}/attachments/{attId}` | `Contract.Read` | – | Presigned URL 5 phút |
| PATCH | `/api/v1/contracts/{id}/metadata` | `Contract.Update` | – | Field không quan trọng (title, ghi chú) khi APPROVED/ACTIVE (CTR-07) |

### 5.2 Endpoint phụ lục

| Method | Path | Permission | Idem-Key | Mô tả |
|---|---|---|---|---|
| GET | `/api/v1/contracts/{id}/addenda` | `Contract.Read` | – | Danh sách phụ lục |
| POST | `/api/v1/contracts/{id}/addenda` | `Addendum.Create` | ✔ | Tạo nháp (kiểm CTR-X1 nếu EXTENSION) |
| GET/PUT | `/api/v1/addenda/{addendumId}` | `Contract.Read` / `Addendum.Update` | `If-Match` | Chi tiết / sửa (DRAFT, REVISION_REQUESTED) |
| POST | `/api/v1/addenda/{addendumId}/submit` | `Addendum.Submit` | ✔ | Gửi duyệt (workflow `ADDENDUM`) |
| POST | `/api/v1/addenda/{addendumId}/cancel` | `Addendum.Update` | ✔ | Hủy |

### 5.3 Ví dụ

`POST /api/v1/contracts`
```json
{
  "customerId": "01928c5e-7a1b-7c3e-9a10-2b4c6d8e0f11",
  "title": "HĐ dịch vụ xếp dỡ container 2027",
  "effectiveFrom": "2027-01-01",
  "effectiveTo": "2027-12-31",
  "value": { "amount": 3600000000.00, "currency": "VND" },
  "paymentTerms": { "paymentDays": 30, "method": "BANK_TRANSFER", "note": "Thanh toán theo bảng thanh toán tháng" },
  "serviceTerms": "Xếp dỡ container tại cảng ABC theo yêu cầu...",
  "services": [
    { "serviceCode": "CONT20_HANDLING", "mandatory": true },
    { "serviceCode": "CONT40_HANDLING", "mandatory": true },
    { "serviceCode": "STORAGE_DAY", "mandatory": false }
  ]
}
```
`201`
```json
{ "id": "0192...c01", "number": "HD-2027-0001", "status": "DRAFT", "revision": 0,
  "requiresESign": true, "signingState": "NOT_REQUIRED", "version": 0,
  "allowedActions": ["UPDATE", "SUBMIT", "CANCEL", "DELETE", "UPLOAD_ATTACHMENT"] }
```

`POST /api/v1/contracts/{id}/submit` (header `Idempotency-Key: 6f1c…`) → `202 Accepted`
```json
{
  "contractId": "0192...c01", "status": "SUBMITTED", "revision": 1,
  "workflow": {
    "instanceId": "0192...w01",
    "currentStep": { "order": 1, "name": "Rà soát KD", "assignees": [ { "id": "...", "fullName": "Nguyễn Trưởng Phòng" } ] },
    "steps": [ { "order": 1, "name": "Rà soát KD", "status": "PENDING" },
               { "order": 2, "name": "Pháp chế", "status": "WAITING" },
               { "order": 3, "name": "Ban Giám đốc", "status": "WAITING" } ]
  }
}
```

`POST /api/v1/contracts/{id}/addenda` (EXTENSION)
```json
{ "type": "EXTENSION", "effectiveFrom": "2027-12-01", "changes": { "type": "EXTENSION", "newEffectiveTo": "2028-12-31" } }
```

`GET /api/v1/contracts/{id}/versions/diff?from=1&to=2`
```json
{ "from": 1, "to": 2,
  "changes": [
    { "path": "paymentTerms.paymentDays", "before": 30, "after": 45 },
    { "path": "services[STORAGE_DAY].mandatory", "before": false, "after": true },
    { "path": "attachments", "added": ["hop-dong-v2.pdf"], "removed": ["hop-dong-v1.pdf"] }
  ] }
```

### 5.4 Mã lỗi

| Code | HTTP | Khi nào |
|---|---|---|
| `CTR_NOT_FOUND` | 404 | Không tồn tại / ngoài phạm vi |
| `CTR_NOT_EDITABLE` | 409 | PUT khi status ∉ {DRAFT, REVISION_REQUESTED} (CTR-01) |
| `CTR_INVALID_STATE` | 409 | Hành động không hợp lệ với trạng thái hiện tại |
| `CTR_CUSTOMER_NOT_ACTIVE` | 409 | KH không tồn tại hoặc SUSPENDED khi tạo/submit (CTR-02, FR-C03) |
| `CTR_INVALID_DATE_RANGE` | 422 | effectiveFrom > effectiveTo |
| `CTR_ATTACHMENT_REQUIRED` | 422 | DocumentType yêu cầu ≥1 tệp và chưa có |
| `CTR_REQUIRED_CONTENT_MISSING` | 422 | Thiếu field bắt buộc theo DocumentType (`errors[]` liệt kê) |
| `CTR_UNKNOWN_SERVICE` | 422 | serviceCode không có trong catalog |
| `CTR_DELETE_NOT_ALLOWED` | 409 | DELETE khi không phải DRAFT hoặc đã từng submit (CTR-06) |
| `CTR_CANCEL_REASON_REQUIRED` | 422 | Hủy ACTIVE không có lý do |
| `CTR_CLONE_NOT_ALLOWED` | 409 | Clone từ trạng thái không cho phép |
| `CTR_CRITICAL_FIELD_READONLY` | 409 | PATCH metadata cố sửa field quan trọng (CTR-07) |
| `CTR_ALREADY_IN_WORKFLOW` | 409 | Submit khi đang có workflow chạy (map từ `WF_ALREADY_RUNNING`) |
| `CTR_VERSION_CONFLICT` | 409 | If-Match lệch |
| `ADD_CONTRACT_NOT_ELIGIBLE` | 409 | Tạo phụ lục khi HĐ không ở APPROVED/ACTIVE (EXTENSION: ACTIVE/EXPIRED) |
| `ADD_EXTENSION_WINDOW` | 409 | CTR-X1: còn > 90 ngày hoặc đã hết hạn > 30 ngày |
| `ADD_EXTENSION_PENDING` | 409 | Đã có phụ lục gia hạn đang chờ |
| `ADD_INVALID_CHANGES` | 422 | `changes` sai schema theo type |
| `ADD_EFFECTIVE_OUT_OF_CONTRACT` | 422 | effectiveFrom ngoài khoảng hiệu lực HĐ (trừ EXTENSION) |
| `ADD_NOT_EDITABLE` / `ADD_INVALID_STATE` | 409 | Tương tự HĐ |

---

## 6. Luồng xử lý

### 6.1 Submit hợp đồng (CTR-02, double submit)

```mermaid
sequenceDiagram
    actor KD as Kinh doanh
    participant F as IdempotencyFilter (F00)
    participant H as SubmitContractHandler
    participant CQ as CustomerQuery
    participant DT as DocumentTypeQuery
    participant AT as AttachmentService
    participant CT as Contract
    participant WF as WorkflowService (F03)
    participant DB as PostgreSQL
    KD->>F: POST /contracts/{id}/submit (Idempotency-Key k)
    F->>DB: INSERT idempotency_request(k) — trùng → trả response cũ
    F->>H: SubmitContractCommand
    H->>DB: load contract (@Version)
    H->>CQ: isActive(customerId)
    H->>DT: rules("CONTRACT") → requireAttachment, requiredFields, requiresESign
    H->>AT: count("CONTRACT", id)
    H->>CT: submit(validator, actor)
    CT->>CT: guard status ∈ {DRAFT, REVISION_REQUESTED}; validate CTR-02; revision++
    H->>DB: INSERT contract_version(revision, snapshot)
    H->>WF: start(CONTRACT, id, actor, ctx{amount, currency, department, customerId})
    WF->>DB: INSERT instance (partial unique) + step 1
    WF-->>H: instanceId, currentStep
    Note over WF,CT: F03 gọi lại handler.onStepStarted(id, 1) → UNDER_REVIEW (cùng tx)
    H->>DB: UPDATE contract · audit · event ContractSubmitted
    DB-->>H: COMMIT
    H-->>KD: 202 {status, workflow progress}
    alt Click 2 lần với key khác
        WF-->>H: WF_ALREADY_RUNNING (partial unique)
        H-->>KD: 409 CTR_ALREADY_IN_WORKFLOW
    end
```

### 6.2 Bước cuối duyệt → Approved → (ký) → Active

```mermaid
sequenceDiagram
    actor BGD as Ban Giám đốc
    participant WF as Workflow (F03)
    participant AH as ContractApprovalHandler
    participant CT as Contract
    participant CLK as BusinessClock
    participant EV as Event registry
    participant SIG as E-Sign (F08)
    participant SCH as Scheduler (F11)
    BGD->>WF: approve last step
    WF->>AH: onApproved(contractId, outcome) [cùng tx]
    AH->>CT: markApproved(clock)
    AH->>AH: INSERT contract_terms gốc (valid_from = effective_from)
    alt requiresESign = true
        CT->>CT: signingState = PENDING
        WF->>EV: DocumentApproved(requiresESign=true)
        EV-->>SIG: tạo SigningSession, render PDF qua DocumentRenderer
        SIG->>AH: SignableDocumentHandler.onSigned(contractId, fileHash)
        AH->>CT: signingState = SIGNED; nếu effective_from ≤ today → activate()
    else không cần ký và effective_from ≤ today
        AH->>CT: activate(clock) cùng tx (CTR-05)
        CT->>EV: ContractActivated
    end
    SCH->>CT: activateDue(today) cho các HĐ APPROVED đủ điều kiện còn lại
```

### 6.3 Phụ lục gia hạn (CTR-X1) và áp dụng theo ngày

```mermaid
sequenceDiagram
    actor KD as Kinh doanh
    participant H as CreateAddendumHandler
    participant CT as Contract
    participant AD as Addendum
    participant WF as Workflow (F03)
    participant SCH as Scheduler (F11)
    participant LS as ContractLifecycleService
    participant PRC as Pricing (F05)
    KD->>H: POST /contracts/{id}/addenda {EXTENSION, newEffectiveTo}
    H->>CT: ensureCanAddAddendum(EXTENSION, clock, policy)
    CT->>CT: ACTIVE ∧ effective_to − today ≤ 90 ∨ EXPIRED ∧ today − effective_to ≤ 30
    H->>AD: createDraft(...) number = HD-2026-0007/PL-02
    KD->>WF: submit addendum (workflow ADDENDUM) → ... → APPROVED
    SCH->>LS: applyDueAddenda(today)
    LS->>AD: SELECT APPROVED WHERE effective_from ≤ today FOR UPDATE SKIP LOCKED
    LS->>CT: applyAddendum(addendum) → effective_to = newEffectiveTo; EXPIRED→ACTIVE nếu cần
    LS->>LS: INSERT contract_terms(valid_from = addendum.effective_from)
    LS->>AD: markApplied()
    LS-->>PRC: event AddendumEffective (PRICE_CHANGE → F05 tạo PriceList version)
```

> Nếu phụ lục được duyệt khi `effectiveFrom ≤ today` → áp dụng ngay trong transaction duyệt (giống CTR-05), không chờ job.

### 6.4 Luồng lỗi: bị từ chối hẳn → clone (CTR-04)

```mermaid
sequenceDiagram
    actor PC as Pháp chế
    actor KD as Kinh doanh
    participant WF as Workflow
    participant CT as Contract (HD-2026-0007)
    participant H as CloneContractHandler
    PC->>WF: reject (comment bắt buộc, OnReject=Terminate)
    WF->>CT: onRejected → REJECTED (kết thúc)
    KD->>CT: PUT /contracts/{id}
    CT-->>KD: 409 CTR_NOT_EDITABLE
    KD->>H: POST /contracts/{id}/clone
    H->>H: copy fields + services + (tùy chọn) attachments; supersedes_contract_id = id
    H-->>KD: 201 HD-2026-0015 (DRAFT)
```

---

## 7. Sự kiện

| Loại | Event | Payload | Tiêu thụ |
|---|---|---|---|
| Pub | `ContractSubmitted` | contractId, number, revision, submitterId | F10 |
| Pub | `ContractApproved` | contractId, number, requiresESign | F10 (F09 dùng `DocumentApproved` của F03) |
| Pub | `ContractActivated` | contractId, number, customerId, effectiveFrom, reason (`SCHEDULE`/`ON_APPROVAL`/`ON_SIGNED`/`EXTENSION`) | F09, F10, F12 |
| Pub | `ContractExpired` | contractId, number, effectiveTo | F09, F10 |
| Pub | `ContractExpiringSoon` | contractId, number, customerId, effectiveTo, daysLeft, recipientIds | F09 |
| Pub | `ContractCancelled` | contractId, number, reason, actorId | F09, F10, F05 (đóng bảng giá scope CONTRACT), F06 |
| Pub | `AddendumSubmitted` / `AddendumApproved` | addendumId, contractId, type | F10 |
| Pub | `AddendumEffective` | addendumId, contractId, type, effectiveFrom, changes | **F05** (PRICE_CHANGE), F09, F10 |
| Con | `CustomerSuspended` | customerId | Ghi cảnh báo lên HĐ DRAFT của KH (không đổi trạng thái) |
| Callback | `ApprovableDocumentHandler` (CONTRACT, ADDENDUM) | – | từ F03 |
| Callback | `SignableDocumentHandler` (CONTRACT) | onSigningStarted / onSigned / onSigningFailed | từ F08 |

```java
public record AddendumEffective(EventMetadata meta, UUID addendumId, UUID contractId,
        String addendumNumber, AddendumType type, LocalDate effectiveFrom, JsonNode changes) {}
```

---

## 8. Business rules & validation

| Rule | Diễn giải | Nơi thực thi | Test |
|---|---|---|---|
| CTR-01 | `update()` ném `CTR_NOT_EDITABLE` nếu status ∉ {DRAFT, REVISION_REQUESTED} | `Contract.update` | Unit tham số hóa 9 trạng thái |
| CTR-02 | Submit: KH tồn tại & ACTIVE; from ≤ to; ≥1 tệp hoặc đủ field bắt buộc theo `DocumentType.submitRules`; ≥1 service; serviceCode hợp lệ | `ContractSubmitValidator` + CHECK | Unit từng điều kiện; IT KH suspended |
| CTR-03 | Không API set APPROVED; `markApproved` package-private, chỉ `ContractApprovalHandler` | Domain + ArchUnit | ArchUnit: không class nào ngoài handler gọi `markApproved` |
| CTR-04 | REJECTED là kết thúc; `cloneAsNewDraft` tạo HĐ mới `supersedes_contract_id` | Domain | Unit + IT |
| CTR-05 | Approved→Active khi `effective_from ≤ today` (+ đã ký nếu cần); activate ngay trong tx duyệt nếu đã đến ngày | Domain + F11 | Unit với `FixedClock`; IT time-travel clock |
| CTR-06 | Không DELETE ≠ DRAFT; hủy ACTIVE cần lý do + permission | API + Domain + CHECK | IT 409/403 |
| CTR-07 | APPROVED/ACTIVE: value, effective, paymentTerms, services read-only; chỉ đổi qua phụ lục | Domain (`patchMetadata` whitelist) | Unit |
| CTR-X1 | EXTENSION chỉ khi còn ≤ 90 ngày (ACTIVE) hoặc hết hạn ≤ 30 ngày (EXPIRED); cấu hình qua `portflow.contract.extension.*` | `Contract.ensureCanAddAddendum` | Unit biên 90/91, 30/31 ngày |
| FR-K06 | Mỗi submit tạo `contract_version`; diff JSON theo field | `SubmitContractHandler` + `ContractDiffService` | Unit diff |
| FR-A02 | Phụ lục dùng workflow `ADDENDUM` riêng | Cấu hình F03 | IT |
| FR-A03 | Điều khoản theo thời điểm qua `contract_terms` | `ContractQuery.getTermsAt` | Unit: phụ lục ngày 15 → ngày 14 trả cũ, ngày 15 trả mới |
| ADD-R1 | `effectiveFrom` phụ lục nằm trong hiệu lực HĐ (trừ EXTENSION) | Domain | Unit |
| ADD-R2 | Mỗi HĐ tối đa 1 EXTENSION đang chờ | Partial unique index | IT song song |
| ADD-R3 | HĐ bị hủy → phụ lục APPROVED chưa áp dụng bị CANCELLED, phụ lục đang duyệt bị hủy workflow | `CancelContractHandler` | IT |
| CTR-R8 | Hết hạn HĐ không tự hủy bảng thanh toán đang chạy (Billing tự kiểm `getActiveAt(period)`) | F07 | IT ở F07 |

Request validation (Bean Validation): `title` 1..255, `value.amount ≥ 0` scale 2, `currency ∈ {VND, USD}`, `paymentDays 0..365`, `services` không trùng `serviceCode`.

---

## 9. Đồng thời, bảo mật, hiệu năng

- **Optimistic lock** `@Version` trên Contract/Addendum; PUT dùng `If-Match`. Callback workflow chạy trong cùng transaction với `WorkflowInstance` nên không xung đột với chính nó; nếu KD đang PUT lúc workflow callback → một bên nhận 409.
- **Double submit:** Idempotency-Key (F00) + partial unique instance (F03). Gửi lại (resubmit) từ REVISION_REQUESTED: gọi `WorkflowService.resubmit(...)` (không gọi `start`). F03 giữ nguyên instance, tăng `round`, chạy lại từ bước 1 theo `resubmitPolicy=RESTART` (xem F03 §3.8) nên partial unique không bị vi phạm.
- **Job vs thao tác người dùng:** `ContractLifecycleService` lấy danh sách bằng `FOR UPDATE SKIP LOCKED`, mỗi HĐ một transaction (F11).
- **Sinh số:** upsert `number_sequence ... RETURNING` – an toàn đồng thời, không trùng.
- **Phân quyền:** `@PreAuthorize("hasPermission(#id,'Contract','submit')")` → PermissionEvaluator (F01) kiểm owner/department; `allowedActions[]` trả cho FE tính từ cùng logic (không lặp quy tắc).
- **Attachment:** chỉ PDF/DOCX/PNG/JPG, ≤ 20 MB, kiểm MIME bằng magic bytes (Apache Tika), SHA-256 lưu DB (F00).
- **Hiệu năng:** list dùng projection; progress workflow lấy batch `progressOf(docType, ids)` để tránh N+1; index partial cho job.

---

## 10. Cấu trúc package

```
com.portflow.contract
├── api/
│   ├── ContractQuery.java, ContractSummary.java, ContractTermsDto.java, ContractServiceDto.java
│   ├── ContractLifecycleService.java          (dùng bởi F11)
│   └── events/ (ContractSubmitted, ContractActivated, ContractExpired, ContractExpiringSoon,
│                ContractCancelled, AddendumApproved, AddendumEffective)
├── domain/
│   ├── Contract.java, ContractStatus.java, ContractTransitions.java, SigningState.java
│   ├── ContractService.java, PaymentTerms.java, ContractNumber.java, ExtensionPolicy.java
│   ├── Addendum.java, AddendumStatus.java, AddendumType.java
│   ├── changes/ (AddendumChanges sealed, PriceChange, Extension, PaymentTermsChange, ServiceAddition)
│   ├── ContractSubmitValidator.java, ContractDiffService.java
│   ├── ContractApprovalHandler.java          (implements ApprovableDocumentHandler – cùng package để gọi markApproved)
│   ├── AddendumApprovalHandler.java
│   └── ContractErrorCode.java, AddendumErrorCode.java
├── application/
│   ├── CreateContractHandler, UpdateContractHandler, SubmitContractHandler, CancelContractHandler,
│   │   CloneContractHandler, DeleteDraftContractHandler
│   ├── CreateAddendumHandler, SubmitAddendumHandler, CancelAddendumHandler
│   ├── ContractLifecycleServiceImpl.java     (activateDue, expireDue, applyDueAddenda, findExpiringSoon)
│   ├── ContractSigningHandler.java           (implements SignableDocumentHandler)
│   ├── ContractQueryService.java             (implements ContractQuery)
│   ├── ContractPdfRenderer.java              (implements DocumentRenderer)
│   └── CustomerSuspendedListener.java
├── infrastructure/
│   ├── ContractRepository, AddendumRepository, ContractVersionRepository, ContractTermsRepository (JPA)
│   ├── ContractNumberGenerator.java (JdbcClient upsert)
│   └── ContractReadRepository.java (JdbcClient)
└── web/ ContractController, AddendumController, dto/...
```

```java
public interface ContractQuery {
    Optional<ContractSummary> getSummary(UUID contractId);
    /** HĐ có ACTIVE trong toàn bộ khoảng? Billing dùng cho PAY-01. */
    boolean isActiveThroughout(UUID contractId, DateRange period);
    Optional<ContractSummary> getActiveAt(UUID contractId, LocalDate date);
    ContractTermsDto getTermsAt(UUID contractId, LocalDate date);           // FR-A03
    List<ContractServiceDto> getServicesAt(UUID contractId, LocalDate date); // mandatory flags cho PAY-04
    List<AddendumSummary> listAppliedAddenda(UUID contractId, DateRange period);
    List<ContractSummary> listByCustomer(UUID customerId, int limit);
    Map<String, Long> countByStatus(UUID customerId);
    /** Bổ sung theo nhu cầu của F07/F12 (đã đối chiếu chéo). */
    UUID departmentOf(UUID contractId);                                     // scope phân quyền (F07)
    default ContractTermsDto getTerms(UUID contractId) { return getTermsAt(contractId, null); } // null = hiện hành
    Optional<ContractDetailDto> getDetail(UUID contractId);                 // F12 tool get_contract (đã áp quyền người gọi)
    ContractVersionDiffDto getVersionDiff(UUID contractId, int fromRevision, int toRevision); // F12 get_contract_diff
    List<ContractSummary> listExpiring(LocalDate before, UUID customerIdOrNull);              // F12 list_expiring_contracts
}

public interface ContractLifecycleService {          // gọi bởi F11, mỗi item 1 transaction
    List<UUID> findDueForActivation(LocalDate today, int limit);
    void activate(UUID contractId, LocalDate today);
    List<UUID> findDueForExpiry(LocalDate today, int limit);
    void expire(UUID contractId, LocalDate today);
    List<UUID> findDueAddenda(LocalDate today, int limit);
    void applyAddendum(UUID addendumId, LocalDate today);
    List<ExpiringContract> findExpiringOn(LocalDate targetDate);   // F11 tính target = today + 30/15/7
}

// Thực thi SPI F03 (Master §5.2)
@Component
class ContractApprovalHandler implements ApprovableDocumentHandler {
    public String documentType() { return "CONTRACT"; }
    public void onStepStarted(UUID id, int stepOrder) { /* SUBMITTED → UNDER_REVIEW */ }
    public void onApproved(UUID id, ApprovalOutcome o) { /* markApproved; terms gốc; activate nếu đủ điều kiện */ }
    public void onRejected(UUID id, String comment) { /* markRejected */ }
    public void onRevisionRequested(UUID id, String comment) { /* markRevisionRequested */ }
    public DocumentSummary summarize(UUID id) { /* number, title, customerName, value */ }
}
```

---

## 11. Test plan & tiêu chí nghiệm thu

**Unit (JUnit 5, không Spring):**
- `ContractTransitionsTest`: mọi cặp (from, action) – hợp lệ chuyển đúng, không hợp lệ ném `CTR_INVALID_STATE` (bảng 9×10).
- `ContractSubmitValidatorTest`, `ExtensionPolicyTest` (biên 90/91, 30/31), `ContractDiffServiceTest`, `AddendumChangesJsonTest`, `getTermsAt` với nhiều phụ lục.
- Activation với `FixedClock`: duyệt ngày 10 khi from=05 → ACTIVE ngay; from=20 → APPROVED; requiresESign → chờ SIGNED.

**Integration (Testcontainers + `FakeWorkflowService` ở S1, workflow thật từ S2):**
- Luồng M1: tạo → submit → 3 bước duyệt → APPROVED (+ ACTIVE nếu đến ngày).
- Submit 2 lần cùng key → 1 instance; khác key → 409.
- Clone từ REJECTED; DELETE DRAFT; cancel ACTIVE không có lý do → 422; KD khác phòng → 404.
- Phụ lục EXTENSION trên HĐ EXPIRED 20 ngày → áp dụng → ACTIVE; 31 ngày → 409.
- PRICE_CHANGE áp dụng → event `AddendumEffective` có trong `event_publication`.
- ArchUnit: chỉ `ContractApprovalHandler` gọi `markApproved`.

| # | Given | When | Then |
|---|---|---|---|
| AC1 | HĐ DRAFT đủ dữ liệu, có 1 tệp | KD submit | 202, SUBMITTED→UNDER_REVIEW, TP KD nhận thông báo, audit có bản ghi |
| AC2 | HĐ UNDER_REVIEW | KD gọi PUT | 409 `CTR_NOT_EDITABLE` |
| AC3 | Bước cuối approve, from ≤ hôm nay, không cần ký | BGĐ approve | HĐ ACTIVE trong cùng transaction, event `ContractActivated(reason=ON_APPROVAL)` |
| AC4 | HĐ cần ký, APPROVED | Simulator trả Signed | `signingState=SIGNED`, HĐ ACTIVE nếu đã đến ngày |
| AC5 | HĐ REVISION_REQUESTED revision 1 | KD sửa điều khoản thanh toán và gửi lại | revision=2, diff 1↔2 có `paymentTerms.paymentDays` |
| AC6 | HĐ ACTIVE còn 120 ngày | Tạo phụ lục EXTENSION | 409 `ADD_EXTENSION_WINDOW` |
| AC7 | Phụ lục PAYMENT_TERMS hiệu lực 15/11 đã APPLIED | `getTermsAt(14/11)` / `(15/11)` | trả điều khoản cũ / mới |
| AC8 | HĐ REJECTED | Clone | HĐ mới DRAFT, `supersedesContractId` = HĐ cũ, số mới |

---

## 12. Task breakdown

| ID | Mô tả | SP | Sprint | Người | Phụ thuộc |
|---|---|---|---|---|---|
| F04-T01 | Migration contract, number_sequence, contract_service, contract_version | 2 | S1 | BE4 | F00 |
| F04-T02 | Domain Contract + bảng chuyển tiếp + unit test | 3 | S1 | BE4 | shared kernel |
| F04-T03 | CRUD Draft API, sinh số, list có scope | 3 | S1 | BE4 | F01, F02 |
| F04-T04 | `ContractQuery` stub (cho F05/F06/F07 dùng sớm) | 1 | S1 | BE4 | – |
| F04-T05 | Attachment upload/download (dùng `AttachmentService` F00) | 2 | S2 | BE4 | F00 MinIO |
| F04-T06 | Submit + validator CTR-02 + contract_version + `WorkflowService.start` | 3 | S2 | BE4 + BE2 | F03 runtime |
| F04-T07 | `ContractApprovalHandler` (SPI) + activation ngay khi duyệt | 2 | S2 | BE4 | F03 |
| F04-T08 | Cancel / Clone / Delete draft / history | 2 | S2 | BE4 | F03 cancel, F10 |
| F04-T09 | `ContractLifecycleService` activate/expire/expiringSoon | 2 | S3 | BE4 | F11 |
| F04-T10 | Addendum: domain, changes sealed types, CRUD, CTR-X1 | 3 | S3 | BE4 | – |
| F04-T11 | Addendum workflow handler + apply (contract_terms, EXPIRED→ACTIVE) + `AddendumEffective` | 3 | S3 | BE4 | F03 |
| F04-T12 | `getTermsAt`, `getServicesAt`, `isActiveThroughout` hoàn chỉnh (FR-A03) | 2 | S4 | BE4 | T11 |
| F04-T13 | Version diff API (FR-K06) | 2 | S4 | BE4 | T06 |
| F04-T14 | `ContractSigningHandler` + `ContractPdfRenderer` (OpenPDF/Flying Saucer) | 3 | S4 | BE4 | F08 |
| F04-T15 | CTR-07 patch metadata, `allowedActions[]` | 1 | S4 | BE4 | F01 |
| F04-T16 | Test biên + seed 2 HĐ demo (1 Active, 1 sắp hết hạn) | 2 | S5 | BE4 | – |

**Tổng:** 36 SP (S1: 9, S2: 9, S3: 8, S4: 8, S5: 2).

---

## 13. Rủi ro & lưu ý triển khai

- **Đừng để workflow biết Contract.** Mọi rẽ nhánh theo giá trị HĐ dùng `contextVars` (amount, department) truyền khi `start` (QĐ-03).
- **Activate trong transaction duyệt** là ngoại lệ "sửa 2 aggregate trong 1 tx" đã được QĐ-02 chấp nhận – ghi chú trong code (`// QĐ-02: same-tx by design`).
- **Ngày nghiệp vụ:** luôn `BusinessClock.today()` (Asia/Ho_Chi_Minh), không `LocalDate.now()` – ArchUnit cấm `LocalDate.now()` trong `domain`.
- **Phụ lục PRICE_CHANGE** là giao điểm với F05: BE4 + BE5 chốt payload `AddendumEffective` trong S3 tuần 1. Nếu F05 trễ, phụ lục vẫn APPLIED, F05 xử lý event sau (event registry giữ lại – at-least-once, consumer phải idempotent theo `addendumId`).
- **Q7 chưa chốt** → code theo phương án B, chỉ cấu hình khác nhau; không hard-code `requiresESign`.
- Resubmit từ REVISION_REQUESTED cần thỏa thuận với F03 về việc đóng instance cũ (partial unique `Running, RevisionRequested`).
- Tệp đính kèm sau APPROVED là bất biến: chặn upload/xóa; PDF ký do F08 render từ snapshot đã duyệt, hash lưu ở `SigningSession`.
