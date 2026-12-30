# F05 – Danh mục dịch vụ & Bảng giá (Service Catalog & Pricing)

> **Cập nhật:** 24/12/2026 · **Nền code hiện tại:** `.NET 10` (`PortFlow.Pricing`, `PortFlow.Pricing.Api`) + `React 19 / TypeScript` (`src/features/catalog`, `src/features/pricing`) · **Schema DB:** `pricing`
> Tham chiếu: [F02](F02-customer.md) · [F03](F03-workflow-engine.md) · [F04](F04-contract-addendum.md) · [F07](F07-billing.md)

> **Cập nhật triển khai thực tế (24/12/2026 — đồng bộ code .NET 10 & React 19):**
> - **Tích hợp đầy đủ Workflow động & Thông báo:** `PricingApproval` cung cấp `DocumentSummary` đầy đủ **tên khách hàng** cho cả bảng giá phạm vi `CUSTOMER` và `CONTRACT` để hiển thị trực quan trên màn Duyệt (`/review/PRICE_LIST/...`). Bảng giá v1 tự động bỏ qua bước `2. Ban Giám đốc`; chỉ khi tạo phiên bản mới giảm giá `> 10%` thì bước Ban Giám đốc mới tự kích hoạt.
> - **Ràng buộc nghiệp vụ đã hoàn thiện:** Chặn chồng ngày hiệu lực (`PRC-03`) hiển thị cảnh báo trực quan ngay lúc soạn thảo và khóa nút gửi duyệt; khóa sửa/hủy bảng giá đã dùng tính tiền (`PRC-05`: `used_in_billing`, `billed_through`); kiểm tra giới hạn ngày trong thời hạn hợp đồng; hỗ trợ đổi tiền tệ ở bản nháp v1 và lọc `latestOnly` phía server.
> - **Giao diện Danh mục & Bảng giá:** Toàn bộ nhãn và thông điệp tiếng Việt đồng nhất (`CatalogPage`, `PriceListPage`, `CreatePriceListPage`, `PriceListDetailPage`); khi chỉ còn 1 thao tác phụ (`Xem trước đơn giá`) nút hiển thị trực tiếp cạnh `Tạo phiên bản mới` thay vì ẩn trong menu `Thêm`; hỗ trợ xem **Lịch sử thay đổi (Audit)** dùng chung và tra cứu đơn giá ưu tiên 4 tầng (`Hợp đồng → Khách hàng → Nhóm DV → Toàn hệ thống`) theo từng ngày.
> - *(Các mục chi tiết bên dưới giữ lại làm đặc tả nghiệp vụ & giải thuật gốc; lưu ý tên package Java `com.portflow.pricing` trong tài liệu gốc tương ứng với `PortFlow.Pricing` trên .NET 10.)*

<!-- GLOSSARY:BEGIN -->
> 📖 **Chú thích mã ký hiệu.** `FR` = yêu cầu chức năng · `NFR` = yêu cầu phi chức năng · `CTR` = quy tắc Hợp đồng · `PRC` = quy tắc Bảng giá · `PAY` = quy tắc Bảng thanh toán · `APR` = quy tắc Phê duyệt · `QĐ` = quyết định thiết kế · `Q` = câu hỏi mở.

<details>
<summary>Các mã dùng trong file này (23)</summary>

| Mã | Ý nghĩa |
|---|---|
| `CTR-04` | Hợp đồng bị từ chối là kết thúc; muốn làm lại phải nhân bản thành hợp đồng mới. |
| `PRC-01` | Bảng giá có phạm vi áp dụng: toàn hệ thống / nhóm dịch vụ / khách hàng / hợp đồng. Trừ loại toàn hệ thống, các loại khác phải chỉ rõ đối tượng. |
| `PRC-02` | Ngày bắt đầu hiệu lực ≤ ngày kết thúc (ngày kết thúc để trống = không thời hạn). |
| `PRC-03` | Không được có 2 bảng giá cùng hiệu lực chồng ngày cho cùng đối tượng và loại dịch vụ. |
| `PRC-04` | Tạo phiên bản mới của bảng giá; khi bản mới có hiệu lực thì bản cũ chuyển "Bị thay thế". |
| `PRC-05` | Bảng giá đã dùng để tính tiền thì không được sửa. |
| `PRC-06` | Bảng giá bị từ chối được sửa lại và gửi tiếp (khác hợp đồng, vì bảng giá là tài liệu nội bộ). |
| `PAY-01` | Chỉ lập bảng thanh toán khi hợp đồng đang hiệu lực và có bảng giá hiệu lực trong kỳ. Giá đổi giữa kỳ thì tách thành 2 dòng. |
| `PAY-03` | Mỗi dòng lưu lại đơn giá tại thời điểm tính ("chụp" đơn giá), để sau này đổi bảng giá thì số cũ không bị đổi theo. |
| `PAY-05` | Đã duyệt/đã ký/đã phát hành thì không sửa; sai thì tạo bảng điều chỉnh tham chiếu bảng gốc. |
| `FR-A02` | Phụ lục có quy trình duyệt riêng |
| `FR-A03` | Sau ngày hiệu lực của phụ lục thì nghiệp vụ dùng thông tin mới |
| `FR-P01` | Bảng giá theo khách hàng / hợp đồng / nhóm / loại dịch vụ |
| `FR-P02` | Nhiều phiên bản, có lịch sử |
| `FR-P03` | Không chồng ngày hiệu lực |
| `FR-P04` | Đã dùng tính tiền thì không sửa |
| `FR-P05` | Danh mục dịch vụ dùng chung (mã, đơn vị tính) |
| `NFR-01` | Toàn vẹn dữ liệu – Hồ sơ không bao giờ nhảy sang trạng thái "không hợp lệ" |
| `NFR-02` | Đồng thời – 2 người bấm duyệt cùng lúc → chỉ 1 người thành công |
| `NFR-06` | Hiệu năng – Danh sách < 0,5 giây với 100 nghìn hồ sơ; tính 10 nghìn dòng sản lượng < 5 giây |
| `QĐ-08` | Chống chồng ngày bảng giá bằng ràng buộc trong database, không chỉ trong code |
| `QĐ-12` | Tiền dùng kiểu số chính xác (không dùng float); chụp lại đơn giá vào bảng thanh toán |
| `Q1` | Thứ tự ưu tiên khi có nhiều bảng giá cùng áp dụng (mặc định: Hợp đồng → Khách hàng → Nhóm dịch vụ → Toàn hệ thống) |

</details>
<!-- GLOSSARY:END -->




---

## 1. Tổng quan

| Mục | Nội dung |
|---|---|
| Mục tiêu | (1) Danh mục dịch vụ dùng chung với đơn vị tính chuẩn, để dòng bảng giá và dòng sản lượng khớp nhau. (2) Bảng giá theo phạm vi, có phiên bản, đi qua workflow, **không bao giờ chồng hiệu lực**. (3) `PricingResolver` trả đơn giá đúng tại từng ngày, chia đoạn khi giá đổi giữa kỳ – đầu vào của Billing. |
| Owner | **BE5** (resolver đồng sở hữu với BE6) |
| Sprint | S1 (catalog, CRUD, DDL) · S2 (version, workflow, effective/supersede) · S3 (resolver v1) · S4 (chia đoạn giữa kỳ, `used_in_billing`, phụ lục) |
| Độ khó | ★★★★☆ |
| MoSCoW | MUST |
| FR | FR-P01, FR-P02, FR-P03, FR-P04, FR-P05, FR-A03 (phần giá) |
| Rule | PRC-01 … PRC-06, PAY-01 (phần resolver), PAY-03 (cung cấp dữ liệu snapshot) |
| NFR | NFR-01 (ràng buộc DB), NFR-02 (đồng thời khi duyệt/tạo), NFR-06 (resolver cho 10k dòng) |
| QĐ liên quan | QĐ-08 (EXCLUDE GiST), QĐ-12 (snapshot, numeric) |
| Ngoài phạm vi | Chiết khấu bậc thang/khuyến mãi; đa tiền tệ quy đổi tỉ giá; giá theo khung giờ; import bảng giá từ Excel |

---

## 2. Phụ thuộc

| Cần từ | Interface | Dùng để |
|---|---|---|
| F00 Foundation | `AggregateRoot`, `Money`, `DateRange`, `BusinessClock`, `DomainException`, idempotency, event registry | Nền |
| F01 Identity | `CurrentUser`, `PermissionEvaluator` | Quyền `Pricing.*`, `Catalog.Manage` |
| F02 Customer | `CustomerQuery.exists/isActive` | Validate scope = CUSTOMER |
| F04 Contract | `ContractQuery.getTerms(contractId)` (customerId, effective range, status) | Validate scope = CONTRACT; resolver tìm customer của hợp đồng |
| F03 Workflow | `WorkflowService.start`, implement `ApprovableDocumentHandler("PRICE_LIST")` | Duyệt bảng giá |
| F04 Contract (event) | `AddendumEffective` (kèm `priceChanges`) | Tạo version bảng giá Contract từ phụ lục |
| F11 Scheduler | gọi `PriceListLifecycleJob` | Approved→Effective, Effective→Expired/Superseded, ExpiringSoon |

| Cung cấp cho | Interface |
|---|---|
| F06 Volume | `ServiceCatalogQuery` (byCode, uomOf) |
| F07 Billing | `ServiceCatalogQuery.mandatoryServices`, `PricingResolver.resolve`, `PricingResolver.markUsed` |
| F12 AI | `PriceListReadApi` (lịch sử giá) |
| F09/F10 | event `PriceListEffective`, `PriceListSuperseded`, `PriceListExpiringSoon` |

```mermaid
flowchart LR
    CUS[F02 Customer] -->|CustomerQuery| PRC
    CON[F04 Contract] -->|ContractQuery| PRC
    CON -. AddendumEffective .-> PRC
    WF[F03 Workflow] <-->|start / ApprovableDocumentHandler| PRC
    SCH[F11 Scheduler] -->|lifecycle job| PRC
    PRC[F05 Pricing] -->|ServiceCatalogQuery| VOL[F06 Volume]
    PRC -->|PricingResolver| BIL[F07 Billing]
    PRC -. events .-> NOTI[F09] & AUD[F10]
```

---

## 3. Thiết kế domain

### 3.1 Quyết định làm rõ phạm vi bảng giá (giải thích PRC-01 và thứ tự ưu tiên Q1)

Thiết kế gốc có hai chỗ chưa khớp: PRC-01 liệt kê scope `Customer | Contract | ServiceGroup | Global`, còn resolver (3.4) lại ưu tiên `Addendum → Contract → Customer → ServiceGroup → Global`. Cột `service_type` cũng trùng ý với `ServiceGroup`. Nhóm chốt như sau:

| Khái niệm | Định nghĩa áp dụng |
|---|---|
| `service_type` | = **mã nhóm dịch vụ** (`service_group.code`) mà bảng giá bao phủ, ví dụ `CONT_HANDLING`, `STORAGE`, `TRUCKING`. Riêng scope GLOBAL dùng `service_type = '*'` (bảng niêm yết mọi nhóm). |
| Scope `CONTRACT` | `scope_id = contract_id`. Giá riêng của một hợp đồng. |
| Scope `CUSTOMER` | `scope_id = customer_id`. Giá chung của khách hàng cho mọi hợp đồng. |
| Scope `SERVICE_GROUP` | `scope_id = service_group.id`. Bảng giá chuẩn của từng nhóm dịch vụ (do phòng KD nhóm đó quản lý). |
| Scope `GLOBAL` | `scope_id = NULL`, `service_type='*'`. Bảng giá niêm yết, fallback cuối. |
| "Addendum" trong chuỗi ưu tiên | **Không phải scope riêng.** Phụ lục loại `PRICE_CHANGE` khi có hiệu lực sẽ sinh **version mới của bảng giá CONTRACT** với `valid_from = addendum.effectiveFrom`, `source_addendum_id` được ghi lại, và version cũ bị cắt `valid_to`. Vì ở cùng một scope không thể có hai bảng giá hiệu lực chồng nhau (PRC-03), "giá phụ lục thắng giá hợp đồng" tự động đúng theo thời gian. |

**Lý do:** giữ một chuỗi version duy nhất cho mỗi hợp đồng → lịch sử giá đọc liền mạch, exclusion constraint vẫn áp dụng được, resolver đơn giản (4 mức thay vì 5). Đánh đổi: phụ lục chỉ có thể thay giá *từ một ngày trở đi*, không thể "chèn" một khoảng giá ngắn rồi trả lại giá cũ (muốn vậy phải làm phụ lục thứ hai).

**Thứ tự ưu tiên chốt:** `CONTRACT (gồm phụ lục) → CUSTOMER → SERVICE_GROUP → GLOBAL`, **xét theo từng dịch vụ** (line-level fallback): nếu bảng giá CONTRACT đang hiệu lực không có dòng cho dịch vụ X thì xuống CUSTOMER để tìm X.

### 3.2 Class diagram

```mermaid
classDiagram
    class ServiceGroup {
        +UUID id
        +String code
        +String name
        +boolean active
    }
    class ServiceItem {
        +UUID id
        +String code
        +String name
        +UUID groupId
        +Uom uom
        +BigDecimal defaultTaxRate
        +boolean mandatoryDefault
        +boolean active
        +rename(name)
        +deactivate()
    }
    class Uom {
        <<enumeration>>
        CONT20
        CONT40
        CONT45
        TEU
        TON
        TRIP
        DAY
        CONT_DAY
        SET
    }
    class PriceList {
        +UUID id
        +PriceScope scope
        +UUID scopeId
        +String serviceType
        +int listVersion
        +int revisionNumber
        +String currency
        +DateRange validity
        +PriceListStatus status
        +boolean usedInBilling
        +LocalDate billedThrough
        +UUID previousVersionId
        +UUID supersededById
        +UUID sourceAddendumId
        +long version
        +updateHeader(cmd)
        +replaceLines(lines)
        +submit()
        +markApproved(today)
        +makeEffective(today)
        +cutValidTo(date)
        +supersede(byId)
        +expire()
        +markRejected(comment)
        +revise()
        +createNewVersion(validFrom) PriceList
        +markUsed(billedThrough)
    }
    class PriceListLine {
        +UUID id
        +String serviceCode
        +Money unitPrice
        +Uom uom
        +BigDecimal minQty
        +String note
    }
    class PriceScope {
        <<enumeration>>
        CONTRACT
        CUSTOMER
        SERVICE_GROUP
        GLOBAL
    }
    class PricingResolver {
        <<domain service>>
        +resolve(ResolveRequest) ResolutionResult
    }
    class PriceSegment {
        <<record>>
        +String serviceCode
        +DateRange range
        +Money unitPrice
        +Uom uom
        +BigDecimal minQty
        +UUID priceListId
        +int priceListVersion
        +PriceScope scope
    }
    class ResolutionResult {
        <<record>>
        +List~PriceSegment~ segments
        +List~PriceGap~ gaps
    }
    ServiceGroup "1" --> "*" ServiceItem
    PriceList "1" *-- "1..*" PriceListLine
    PriceList --> PriceScope
    PriceListLine ..> ServiceItem : by code
    PricingResolver ..> PriceList : reads candidates
    PricingResolver --> ResolutionResult
    ResolutionResult *-- PriceSegment
```

### 3.3 Máy trạng thái PriceList

```mermaid
stateDiagram-v2
    [*] --> Draft
    Draft --> Submitted: submit (workflow.start)
    Draft --> Cancelled: cancel (chưa từng submit)
    Submitted --> Approved: workflow bước cuối approve<br/>(valid_from > today)
    Submitted --> Effective: workflow approve và valid_from ≤ today
    Submitted --> Rejected: reject
    Submitted --> Draft: request revision (revision+1)
    Rejected --> Draft: revise (PRC-06, revision+1)
    Approved --> Effective: scheduler khi valid_from đến
    Effective --> Superseded: version kế tiếp Effective (PRC-04)
    Effective --> Expired: valid_to < today và không có version kế tiếp
    Superseded --> [*]
    Expired --> [*]
    Cancelled --> [*]
    note right of Effective
        UsedInBilling=true: không sửa,
        chỉ còn Superseded/Expired (PRC-05)
    end note
```

| Từ \ Đến | Draft | Submitted | Approved | Effective | Superseded | Expired | Rejected | Cancelled |
|---|---|---|---|---|---|---|---|---|
| Draft | – | ✔ submit | | | | | | ✔ |
| Submitted | ✔ revision | | ✔ | ✔ | | | ✔ | |
| Approved | | | | ✔ | | | | |
| Effective | | | | | ✔ | ✔ | | |
| Rejected | ✔ revise | | | | | | | |

Mọi chuyển tiếp khác → `PRC_INVALID_TRANSITION` (409). Hành động sửa (`updateHeader`, `replaceLines`) chỉ hợp lệ ở `Draft`.

> **Hai điểm khác với Contract (CTR-04):** PriceList cho `Rejected → Draft` (giữ id, `revision_number+1`) vì là tài liệu nội bộ (PRC-06). `listVersion` (phiên bản nghiệp vụ, đổi khi tạo bảng giá thay thế) **khác** `revisionNumber` (số lần sửa lại cùng một bản trước khi duyệt) và **khác** `version` (cột optimistic lock).

### 3.4 Thuật toán version mới & supersede (PRC-04)

```
createNewVersion(fromId, validFrom):
  base = repo.get(fromId)                         // phải là bản mới nhất của chuỗi (scope, scopeKey, serviceType)
  guard base.status ∈ {Approved, Effective}       // PRC_VERSION_NOT_LATEST nếu đã có version sau
  guard validFrom > base.validFrom                // PRC_NEW_VERSION_DATE_INVALID
  guard base.billedThrough == null || validFrom > base.billedThrough   // PRC_RETROACTIVE_BILLED
  new = copy header + lines, listVersion = maxVersion+1, status = Draft,
        previousVersionId = base.id, validFrom = validFrom, validTo = base.validTo

onApproved(newId, today):                          // gọi bởi ApprovableDocumentHandler, cùng transaction workflow
  new  = repo.getForUpdate(newId)
  prev = new.previousVersionId? repo.getForUpdate(prev) : null
  if prev != null and prev.status ∈ {Approved, Effective}:
      prev.cutValidTo(new.validFrom − 1)           // vẫn Effective tới ngày đó
      prev.supersededById = new.id
  new.markApproved()
  if new.validFrom ≤ today: activate(new, prev)    // ngay trong transaction
  // nếu không: scheduler F11 sẽ activate khi tới ngày

activate(new, prev):
  new.makeEffective()                 → PriceListEffective
  if prev != null: prev.supersede(new.id) → PriceListSuperseded
```

### 3.5 PricingResolver (domain service thuần, không Spring)

**Input:** `ResolveRequest(contractId, customerId, Map<serviceCode, groupCode>, DateRange period, List<PriceListSnapshot> candidates)` – application layer nạp sẵn `candidates` (mọi bảng giá có status ∈ {`EFFECTIVE`, `SUPERSEDED`, `EXPIRED`} và validity giao với kỳ, thuộc 4 scope liên quan). Nhờ vậy resolver là hàm thuần, test bằng JUnit không cần DB.

> **Lưu ý quan trọng:** khi tính lại kỳ quá khứ, version cũ đã chuyển `SUPERSEDED` nhưng vẫn là giá đúng cho ngày cũ. Resolver **phải** xét cả `SUPERSEDED`/`EXPIRED`, chỉ loại `DRAFT/SUBMITTED/REJECTED/CANCELLED/APPROVED` (Approved chưa hiệu lực không thể phủ quá khứ). Không có chồng lấn nhờ `valid_to` đã bị cắt.

**Pseudo-code**

```
resolve(req):
  segments = [], gaps = []
  for (service, group) in req.services:
     levels = [
       candidates where scope=CONTRACT      and scopeId=req.contractId and serviceType=group,
       candidates where scope=CUSTOMER      and scopeId=req.customerId and serviceType=group,
       candidates where scope=SERVICE_GROUP and serviceType=group,
       candidates where scope=GLOBAL        and serviceType='*' ]
     // chỉ giữ list có dòng cho service
     levels = levels.map(l -> l.filter(pl -> pl.hasLine(service)))
     // điểm cắt = mọi validFrom và validTo+1 nằm trong kỳ, cộng 2 đầu kỳ
     cuts = sorted({period.from, period.to+1} ∪ {pl.validFrom, pl.validTo+1 | pl ∈ levels, ∈ (period.from, period.to]})
     raw = []
     for each [a, b) consecutive in cuts:
        winner = first level L with exactly one pl ∈ L where pl.validity ⊇ [a, b-1]
        if winner == null: gaps += PriceGap(service, [a, b-1])
        else raw += PriceSegment(service, [a, b-1], winner.line(service), winner)
     segments += mergeAdjacent(raw)     // gộp đoạn liền kề cùng priceListId
  return ResolutionResult(segments, gaps)
```

Nếu một level có >1 list phủ cùng ngày (không thể nếu DB đúng) → ném `IllegalStateException` – đây là bug, không phải lỗi nghiệp vụ.

**Ví dụ minh họa (FR-A03): kỳ 01/10/2026 – 31/10/2026, hợp đồng HĐ-001 của KH ACME**

| Bảng giá | Scope | Version | Hiệu lực | STO-CONT-DAY | LIFT-CONT20 | TRUCK-TRIP |
|---|---|---|---|---|---|---|
| PL-G | GLOBAL `*` | 3 | 01/01/2026 – ∞ | 120.000 | 450.000 | 1.800.000 |
| PL-C | CUSTOMER ACME / STORAGE | 1 | 01/01/2026 – ∞ | 100.000 | – | – |
| PL-K1 | CONTRACT HĐ-001 / STORAGE | 1 | 01/03/2026 – **14/10/2026** (bị cắt) | 90.000 | – | – |
| PL-K2 | CONTRACT HĐ-001 / STORAGE (từ phụ lục PL-01, hiệu lực 15/10) | 2 | 15/10/2026 – ∞ | 80.000 | – | – |
| PL-SG | SERVICE_GROUP CONT_HANDLING | 2 | 01/10/2026 – 20/10/2026 | – | 420.000 | – |

**Kết quả resolver**

| Dịch vụ | Đoạn | Đơn giá | Nguồn |
|---|---|---|---|
| STO-CONT-DAY | 01/10 – 14/10 | 90.000 | PL-K1 v1 (CONTRACT) |
| STO-CONT-DAY | 15/10 – 31/10 | 80.000 | PL-K2 v2 (CONTRACT, phụ lục) |
| LIFT-CONT20 | 01/10 – 20/10 | 420.000 | PL-SG v2 (SERVICE_GROUP) |
| LIFT-CONT20 | 21/10 – 31/10 | 450.000 | PL-G v3 (GLOBAL) |
| TRUCK-TRIP | 01/10 – 31/10 | 1.800.000 | PL-G v3 (GLOBAL) |

Billing nhân mỗi đoạn với sản lượng **trong đúng khoảng ngày đó** (F06 cung cấp `VolumeQuery.aggregateDaily`).

---

## 4. Mô hình dữ liệu

```mermaid
erDiagram
    SERVICE_GROUP ||--o{ SERVICE : groups
    PRICE_LIST ||--|{ PRICE_LIST_LINE : contains
    SERVICE ||--o{ PRICE_LIST_LINE : "priced as (by code)"
    PRICE_LIST ||--o| PRICE_LIST : "previous_version"
    SERVICE_GROUP {
        uuid id PK
        text code UK
        text name
        boolean active
    }
    SERVICE {
        uuid id PK
        text code UK
        text name
        uuid group_id FK
        text uom
        numeric default_tax_rate
        boolean mandatory_default
        boolean active
    }
    PRICE_LIST {
        uuid id PK
        text scope
        uuid scope_id
        uuid scope_key "generated"
        text service_type
        int list_version
        int revision_number
        text currency
        text status
        date valid_from
        date valid_to
        boolean used_in_billing
        date billed_through
        uuid previous_version_id FK
        uuid superseded_by_id
        uuid source_addendum_id
        bigint version
    }
    PRICE_LIST_LINE {
        uuid id PK
        uuid price_list_id FK
        text service_code
        numeric unit_price
        text uom
        numeric min_qty
        text note
    }
```

### 4.1 Flyway `V2026_10_20_0900__pricing_catalog_init.sql` (S1)

```sql
CREATE SCHEMA IF NOT EXISTS pricing;

CREATE TABLE pricing.service_group (
    id          uuid PRIMARY KEY,
    code        text NOT NULL UNIQUE CHECK (code ~ '^[A-Z0-9_]{2,40}$'),
    name        text NOT NULL,
    active      boolean NOT NULL DEFAULT true,
    created_at  timestamptz NOT NULL DEFAULT now(),
    created_by  uuid,
    updated_at  timestamptz,
    updated_by  uuid,
    version     bigint NOT NULL DEFAULT 0
);

CREATE TABLE pricing.service (
    id                uuid PRIMARY KEY,
    code              text NOT NULL UNIQUE CHECK (code ~ '^[A-Z0-9_-]{2,40}$'),
    name              text NOT NULL,
    group_id          uuid NOT NULL REFERENCES pricing.service_group(id),
    uom               text NOT NULL CHECK (uom IN ('CONT20','CONT40','CONT45','TEU','TON','TRIP','DAY','CONT_DAY','SET')),
    default_tax_rate  numeric(5,4) NOT NULL DEFAULT 0.08 CHECK (default_tax_rate >= 0 AND default_tax_rate < 1),
    mandatory_default boolean NOT NULL DEFAULT false,
    active            boolean NOT NULL DEFAULT true,
    created_at        timestamptz NOT NULL DEFAULT now(),
    created_by        uuid,
    updated_at        timestamptz,
    updated_by        uuid,
    version           bigint NOT NULL DEFAULT 0
);
CREATE INDEX ix_service_group ON pricing.service(group_id) WHERE active;
```

> `uom` **không đổi được** sau khi dịch vụ đã xuất hiện trong bất kỳ dòng bảng giá/sản lượng nào (domain chặn, `PRC_SERVICE_IN_USE`). Đổi đơn vị = tạo dịch vụ mới.

### 4.2 Flyway `V2026_10_22_0900__pricing_price_list_init.sql` (S1)

```sql
CREATE EXTENSION IF NOT EXISTS btree_gist;

CREATE TABLE pricing.price_list (
    id                   uuid PRIMARY KEY,
    code                 text NOT NULL UNIQUE,                 -- BG-2026-000123, sinh ở app
    scope                text NOT NULL CHECK (scope IN ('CONTRACT','CUSTOMER','SERVICE_GROUP','GLOBAL')),
    scope_id             uuid,
    -- NULL không bằng NULL trong EXCLUDE → hai bảng GLOBAL sẽ không bao giờ va chạm.
    -- Dùng cột sinh ra với sentinel để GLOBAL cũng bị kiểm tra chồng lấn.
    scope_key            uuid GENERATED ALWAYS AS (COALESCE(scope_id, '00000000-0000-0000-0000-000000000000'::uuid)) STORED,
    service_type         text NOT NULL,                        -- service_group.code hoặc '*'
    name                 text NOT NULL,
    list_version         int  NOT NULL CHECK (list_version >= 1),
    revision_number      int  NOT NULL DEFAULT 0,
    currency             char(3) NOT NULL DEFAULT 'VND',
    status               text NOT NULL CHECK (status IN ('DRAFT','SUBMITTED','APPROVED','EFFECTIVE','SUPERSEDED','EXPIRED','REJECTED','CANCELLED')),
    valid_from           date NOT NULL,
    valid_to             date,                                  -- NULL = vô thời hạn
    used_in_billing      boolean NOT NULL DEFAULT false,
    billed_through       date,                                  -- ngày cuối cùng đã dùng để lập bảng thanh toán
    previous_version_id  uuid REFERENCES pricing.price_list(id),
    superseded_by_id     uuid REFERENCES pricing.price_list(id),
    source_addendum_id   uuid,                                  -- tham chiếu logic sang contract.addendum (không FK xuyên schema)
    workflow_instance_id uuid,
    note                 text,
    created_at           timestamptz NOT NULL DEFAULT now(),
    created_by           uuid,
    updated_at           timestamptz,
    updated_by           uuid,
    version              bigint NOT NULL DEFAULT 0,

    CONSTRAINT ck_pl_range   CHECK (valid_to IS NULL OR valid_from <= valid_to),                       -- PRC-02
    CONSTRAINT ck_pl_scope   CHECK ((scope = 'GLOBAL') = (scope_id IS NULL)),                          -- PRC-01
    CONSTRAINT ck_pl_global  CHECK (scope <> 'GLOBAL' OR service_type = '*'),
    CONSTRAINT ck_pl_billed  CHECK (billed_through IS NULL OR used_in_billing),
    CONSTRAINT uq_pl_version UNIQUE (scope, scope_key, service_type, list_version),
    -- PRC-03: chống chồng lấn hiệu lực ở mức DB.
    -- DEFERRABLE INITIALLY DEFERRED: kiểm tra lúc COMMIT → thứ tự UPDATE cũ/mới trong cùng transaction
    -- (supersede) không quan trọng; Hibernate không đảm bảo thứ tự flush các UPDATE.
    CONSTRAINT ex_pl_overlap EXCLUDE USING gist (
        scope        WITH =,
        scope_key    WITH =,
        service_type WITH =,
        daterange(valid_from, valid_to, '[]') WITH &&
    ) WHERE (status IN ('APPROVED','EFFECTIVE','SUPERSEDED','EXPIRED'))
      DEFERRABLE INITIALLY DEFERRED
);

-- Một chuỗi chỉ có tối đa 1 bản đang "trên đường duyệt" (chống tạo 2 version mới song song)
CREATE UNIQUE INDEX uq_pl_one_pending ON pricing.price_list (scope, scope_key, service_type)
    WHERE status IN ('DRAFT','SUBMITTED') AND previous_version_id IS NOT NULL;

CREATE INDEX ix_pl_resolve ON pricing.price_list (scope, scope_key, service_type, valid_from)
    WHERE status IN ('EFFECTIVE','SUPERSEDED','EXPIRED');
CREATE INDEX ix_pl_lifecycle ON pricing.price_list (status, valid_from) WHERE status IN ('APPROVED','EFFECTIVE');
CREATE INDEX ix_pl_scope_lookup ON pricing.price_list (scope_id) WHERE scope_id IS NOT NULL;

CREATE TABLE pricing.price_list_line (
    id             uuid PRIMARY KEY,
    price_list_id  uuid NOT NULL REFERENCES pricing.price_list(id) ON DELETE CASCADE,
    service_code   text NOT NULL,
    unit_price     numeric(18,2) NOT NULL CHECK (unit_price >= 0),
    uom            text NOT NULL,
    min_qty        numeric(18,3) NOT NULL DEFAULT 0 CHECK (min_qty >= 0),
    note           text,
    CONSTRAINT uq_pll_service UNIQUE (price_list_id, service_code)
);
CREATE INDEX ix_pll_service ON pricing.price_list_line (service_code);
```

> **Vì sao exclusion gồm cả SUPERSEDED/EXPIRED?** Để dữ liệu lịch sử cũng không chồng – resolver tính lại kỳ quá khứ vẫn ra đúng một giá. Bản DRAFT/SUBMITTED/REJECTED được phép chồng (đang soạn).
>
> **Vì sao không dùng `COALESCE(valid_to,'infinity')`?** `daterange(x, NULL, '[]')` trong PostgreSQL đã là khoảng không giới hạn trên, gọn hơn và đúng ngữ nghĩa.

### 4.3 Map lỗi DB → nghiệp vụ

| SQLState | Constraint | Mã lỗi |
|---|---|---|
| `23P01` | `ex_pl_overlap` | `PRC_OVERLAP` (409) |
| `23505` | `uq_pl_version`, `uq_pl_one_pending` | `PRC_VERSION_CONFLICT` (409) |
| `23505` | `uq_pll_service` | `PRC_DUPLICATE_LINE` (422) |
| `23514` | `ck_pl_*` | `PRC_INVALID_RANGE` / `PRC_SCOPE_INVALID` (422) |

Vì constraint DEFERRED nên vi phạm nổ lúc commit (`DataIntegrityViolationException` bọc trong exception của transaction manager). `PricingExceptionTranslator` (`@RestControllerAdvice` cấp module, order cao hơn handler chung) unwrap tới `PSQLException`, đọc `getSQLState()` + `getServerErrorMessage().getConstraint()`.

---

## 5. API

Prefix `/api/v1`. Quyền: `Catalog.Read`, `Catalog.Manage`, `Pricing.Read`, `Pricing.Create`, `Pricing.Submit`.

| Method | Path | Quyền | Idem. | Mô tả |
|---|---|---|---|---|
| GET | `/service-groups` | Catalog.Read | | Danh sách nhóm |
| POST | `/service-groups` | Catalog.Manage | ✔ | Tạo nhóm |
| GET | `/services?groupCode&active&q` | Catalog.Read | | Danh mục dịch vụ |
| POST | `/services` | Catalog.Manage | ✔ | Tạo dịch vụ |
| PUT | `/services/{id}` | Catalog.Manage | | Sửa tên/thuế/mandatory (uom chỉ khi chưa dùng) |
| POST | `/services/{id}/deactivate` | Catalog.Manage | ✔ | Ngưng dịch vụ (không xóa) |
| GET | `/price-lists?scope&scopeId&serviceType&status&validAt&page&size` | Pricing.Read | | Tìm kiếm |
| POST | `/price-lists` | Pricing.Create | ✔ | Tạo bảng giá mới (Draft, version 1) |
| GET | `/price-lists/{id}` | Pricing.Read | | Chi tiết + dòng + tiến trình workflow |
| PUT | `/price-lists/{id}` | Pricing.Create + owner | | Sửa header (Draft) – `If-Match: version` |
| PUT | `/price-lists/{id}/lines` | Pricing.Create + owner | | Thay toàn bộ dòng (Draft) |
| POST | `/price-lists/{id}/submit` | Pricing.Submit + owner | ✔ | Gửi duyệt → workflow |
| POST | `/price-lists/{id}/revise` | Pricing.Create + owner | ✔ | Rejected → Draft (PRC-06) |
| POST | `/price-lists/{id}/cancel` | Pricing.Create + owner | ✔ | Draft (chưa submit) → Cancelled |
| POST | `/price-lists/{id}/new-version` | Pricing.Create | ✔ | Tạo version kế tiếp `{validFrom}` |
| GET | `/price-lists/{id}/versions` | Pricing.Read | | Chuỗi version của cùng (scope, scopeId, serviceType) |
| GET | `/price-lists/{id}/compare?with={otherId}` | Pricing.Read | | Diff dòng giữa 2 version |
| GET | `/price-lists/overlap-check?scope&scopeId&serviceType&validFrom&validTo&excludeId` | Pricing.Read | | Kiểm tra trước khi lưu (UI cảnh báo sớm) |
| GET | `/price-lists/resolve?contractId&serviceCode&from&to` | Pricing.Read | | Xem trước đơn giá (gọi resolver) |

### 5.1 Ví dụ

**POST `/price-lists`**
```json
{
  "scope": "CONTRACT",
  "scopeId": "0192a9b0-1c2d-7e3f-9a10-5b6c7d8e9f01",
  "serviceType": "STORAGE",
  "name": "Giá lưu bãi HĐ-001",
  "currency": "VND",
  "validFrom": "2026-03-01",
  "validTo": null,
  "lines": [
    { "serviceCode": "STO-CONT-DAY", "unitPrice": 90000, "uom": "CONT_DAY", "minQty": 0 },
    { "serviceCode": "STO-REEFER-DAY", "unitPrice": 250000, "uom": "CONT_DAY", "minQty": 0 }
  ]
}
```
→ `201 Created`
```json
{
  "id": "0192aa01-...",
  "code": "BG-2026-000123",
  "scope": "CONTRACT", "scopeId": "0192a9b0-...", "serviceType": "STORAGE",
  "listVersion": 1, "revisionNumber": 0, "status": "DRAFT",
  "validFrom": "2026-03-01", "validTo": null,
  "usedInBilling": false, "version": 0,
  "lines": [ { "id": "...", "serviceCode": "STO-CONT-DAY", "serviceName": "Lưu bãi cont/ngày", "unitPrice": 90000, "uom": "CONT_DAY", "minQty": 0 } ]
}
```

**POST `/price-lists/{id}/new-version`** `{ "validFrom": "2026-10-15", "copyLines": true }` → `201` bản Draft `listVersion=2`, `previousVersionId=id`.

**GET `/price-lists/resolve?contractId=...&serviceCode=STO-CONT-DAY&from=2026-10-01&to=2026-10-31`**
```json
{
  "segments": [
    { "serviceCode": "STO-CONT-DAY", "from": "2026-10-01", "to": "2026-10-14", "unitPrice": 90000, "currency": "VND", "uom": "CONT_DAY",
      "priceListId": "...K1", "priceListVersion": 1, "scope": "CONTRACT" },
    { "serviceCode": "STO-CONT-DAY", "from": "2026-10-15", "to": "2026-10-31", "unitPrice": 80000, "currency": "VND", "uom": "CONT_DAY",
      "priceListId": "...K2", "priceListVersion": 2, "scope": "CONTRACT", "sourceAddendumId": "..." }
  ],
  "gaps": []
}
```

**GET `/price-lists/{id}/compare?with={otherId}`**
```json
{
  "left":  { "id": "...K1", "listVersion": 1 },
  "right": { "id": "...K2", "listVersion": 2 },
  "lines": [
    { "serviceCode": "STO-CONT-DAY",   "change": "CHANGED", "left": 90000, "right": 80000, "deltaPct": -11.11 },
    { "serviceCode": "STO-REEFER-DAY", "change": "UNCHANGED", "left": 250000, "right": 250000 },
    { "serviceCode": "STO-DG-DAY",     "change": "ADDED", "right": 300000 }
  ],
  "headerChanges": { "validFrom": ["2026-03-01", "2026-10-15"] }
}
```

### 5.2 Mã lỗi

| Code | HTTP | Khi nào |
|---|---|---|
| `PRC_NOT_FOUND` | 404 | Không có bảng giá / dịch vụ |
| `PRC_NOT_EDITABLE` | 409 | Sửa khi status ≠ Draft |
| `PRC_INVALID_TRANSITION` | 409 | Chuyển trạng thái không có trong bảng §3.3 |
| `PRC_OVERLAP` | 409 | Chồng hiệu lực (domain pre-check hoặc 23P01) – `detail` liệt kê bảng giá bị chồng |
| `PRC_SCOPE_INVALID` | 422 | GLOBAL có scopeId; scope khác thiếu scopeId; SERVICE_GROUP mà serviceType ≠ code của group |
| `PRC_SCOPE_TARGET_INVALID` | 422 | Customer không tồn tại/Suspended; Contract không ở Draft/Approved/Active |
| `PRC_INVALID_RANGE` | 422 | `validFrom > validTo` (PRC-02) |
| `PRC_EMPTY_LINES` | 422 | Submit khi không có dòng |
| `PRC_DUPLICATE_LINE` | 422 | 2 dòng cùng serviceCode |
| `PRC_LINE_UOM_MISMATCH` | 422 | `uom` dòng ≠ uom catalog |
| `PRC_SERVICE_INACTIVE` | 422 | Dòng dùng dịch vụ đã ngưng |
| `PRC_SERVICE_NOT_IN_GROUP` | 422 | Dịch vụ không thuộc `serviceType` (trừ GLOBAL) |
| `PRC_SERVICE_CODE_DUPLICATE` | 409 | Trùng mã dịch vụ |
| `PRC_SERVICE_IN_USE` | 409 | Đổi uom dịch vụ đã dùng |
| `PRC_USED_IN_BILLING` | 409 | Thao tác bị chặn vì đã dùng lập bảng thanh toán (PRC-05) |
| `PRC_VERSION_NOT_LATEST` | 409 | Tạo version từ bản không phải bản mới nhất |
| `PRC_VERSION_CONFLICT` | 409 | Đã có version mới đang Draft/Submitted |
| `PRC_NEW_VERSION_DATE_INVALID` | 422 | `validFrom` version mới ≤ `validFrom` bản trước |
| `PRC_RETROACTIVE_BILLED` | 409 | `validFrom` version mới ≤ `billedThrough` của bản trước → phải làm hồ sơ điều chỉnh |
| `PRC_NO_PRICE` | 422 | `resolve` có gap (Billing map thành `PAY_PRICE_NOT_FOUND`) |

---

## 6. Luồng xử lý

### 6.1 Tạo version mới, duyệt và supersede (PRC-04)

```mermaid
sequenceDiagram
    actor KD as Kinh doanh
    participant API as PriceList API
    participant H as PriceListCommandService
    participant PL as PriceList (aggregate)
    participant WF as WorkflowService
    participant DB as PostgreSQL
    KD->>API: POST /price-lists/{v1}/new-version {validFrom: 2026-10-15}
    API->>H: NewVersionCommand
    H->>DB: SELECT v1 FOR UPDATE
    H->>PL: v1.createNewVersion(2026-10-15) → guard latest, date, billedThrough
    H->>DB: INSERT v2 (DRAFT, previous=v1) — uq_pl_one_pending
    H-->>KD: 201 v2
    KD->>API: POST /price-lists/{v2}/submit (Idempotency-Key)
    H->>PL: v2.submit() → guard lines, uom, overlap pre-check (bỏ qua v1 vì sẽ bị cắt)
    H->>WF: start(PRICE_LIST, v2, ctx{scope, serviceType, maxDeltaPct})
    H->>DB: UPDATE v2 SUBMITTED · audit · outbox
    Note over WF: ... các bước duyệt (F03) ...
    WF->>H: onApproved(v2) [cùng transaction với bước cuối]
    H->>DB: SELECT v1, v2 FOR UPDATE
    H->>PL: v1.cutValidTo(2026-10-14); v1.supersededById=v2
    H->>PL: v2.markApproved(); if validFrom ≤ today → v2.makeEffective(), v1.supersede()
    H->>DB: UPDATE v1, v2 · audit · outbox(PriceListEffective, PriceListSuperseded)
    DB-->>H: COMMIT → EXCLUDE (deferred) kiểm tra tại đây
```

### 6.2 Lỗi chồng lấn do hai request đồng thời (TOCTOU – QĐ-08)

```mermaid
sequenceDiagram
    participant T1 as Tx1 (duyệt PL-A)
    participant T2 as Tx2 (duyệt PL-B cùng scope/ngày)
    participant DB as PostgreSQL
    T1->>DB: domain check: không thấy chồng ✔
    T2->>DB: domain check: không thấy chồng ✔ (T1 chưa commit)
    T1->>DB: UPDATE PL-A status=APPROVED · COMMIT ✔
    T2->>DB: UPDATE PL-B status=APPROVED · COMMIT
    DB-->>T2: ERROR 23P01 ex_pl_overlap
    T2-->>T2: rollback toàn bộ (cả bước workflow)
    Note over T2: Translator → 409 PRC_OVERLAP, step vẫn Pending, người duyệt thấy lỗi rõ
```

### 6.3 Phụ lục đổi giá → version Contract mới

```mermaid
sequenceDiagram
    participant CON as Contract module
    participant EV as Event registry
    participant L as AddendumPriceChangeListener (pricing)
    participant PL as PriceList
    participant DB as PostgreSQL
    CON->>EV: AddendumEffective{addendumId, contractId, effectiveFrom, priceChanges[]}
    EV->>L: @ApplicationModuleListener (transaction mới, idempotent theo eventId)
    L->>DB: tìm bản CONTRACT mới nhất cho mỗi serviceType bị đổi
    alt chưa có bảng giá CONTRACT
        L->>PL: tạo v1 từ dòng CUSTOMER/GLOBAL hiện hành + áp priceChanges
    else đã có
        L->>PL: base.createNewVersion(effectiveFrom), áp priceChanges
    end
    L->>PL: approveFromAddendum() — bỏ qua workflow vì phụ lục đã được duyệt (ghi audit "approvedVia=ADDENDUM")
    L->>DB: cắt v cũ, v mới EFFECTIVE (nếu effectiveFrom ≤ today) · outbox
    Note over L: Nếu PRC_RETROACTIVE_BILLED → không rollback event,<br/>ghi audit + thông báo Admin/KD để làm hồ sơ điều chỉnh
```

### 6.4 Resolve cho Billing

```mermaid
sequenceDiagram
    participant B as Billing (CreatePaymentSheetHandler)
    participant R as PricingResolverFacade (pricing.api)
    participant Q as PriceListCandidateQuery
    participant D as PricingResolver (domain thuần)
    B->>R: resolve(contractId, serviceCodes, period)
    R->>R: ContractQuery.getTerms → customerId; catalog → group của từng service
    R->>Q: load candidates (1 query, ix_pl_resolve)
    R->>D: resolve(request)
    D-->>R: ResolutionResult(segments, gaps)
    R-->>B: result (gaps ≠ ∅ → Billing ném PAY_PRICE_NOT_FOUND)
    B->>R: markUsed(priceListIds, billedThrough=period.to) [cùng transaction]
```

---

## 7. Sự kiện

**Phát ra** (record ở `com.portflow.pricing.api.events`, kèm `EventMetadata`):

| Event | Khi nào | Payload |
|---|---|---|
| `PriceListSubmitted` | submit | priceListId, code, scope, scopeId, serviceType, listVersion, submitterId |
| `PriceListEffective` | → EFFECTIVE | priceListId, code, scope, scopeId, serviceType, listVersion, validFrom, validTo, previousVersionId |
| `PriceListSuperseded` | → SUPERSEDED | priceListId, supersededById, validTo |
| `PriceListExpired` | → EXPIRED | priceListId, validTo |
| `PriceListExpiringSoon` | F11 job, ngưỡng 30/15/7 ngày | priceListId, code, scopeId, validTo, daysLeft, ownerId |
| `PriceListRejected` | onRejected | priceListId, comment |

**Tiêu thụ**

| Event | Nguồn | Xử lý |
|---|---|---|
| `AddendumEffective` | F04 | §6.3 – listener idempotent (bảng inbox, consumer=`pricing.addendum`) |
| `CustomerSuspended` | F02 | Không đổi bảng giá đang chạy; chặn **tạo mới** bảng giá CUSTOMER (check lúc tạo qua `CustomerQuery`) |

Workflow callback (`onApproved/onRejected/onRevisionRequested`) **không** đi qua event mà qua `ApprovableDocumentHandler` đồng bộ trong cùng transaction (theo F03).

---

## 8. Business rules & validation

| Rule | Nội dung | Nơi thực thi | Cách test |
|---|---|---|---|
| PRC-01 | Scope ≠ GLOBAL ⇒ scopeId bắt buộc; GLOBAL ⇒ scopeId null, serviceType `*` | Domain (`PriceScopeSpec`) + CHECK `ck_pl_scope`, `ck_pl_global` | Unit + integration chèn SQL thô vi phạm |
| PRC-02 | `validFrom ≤ validTo`, `validTo` null = vô hạn | `DateRange` ctor + CHECK | Unit |
| PRC-03 | Không chồng hiệu lực cùng (scope, scopeKey, serviceType) | Domain pre-check (`overlap-check` query) + EXCLUDE deferred | Integration: 2 thread duyệt song song → đúng 1 thành công; GLOBAL × 2 chồng → lỗi |
| PRC-04 | Version mới Effective → cũ Superseded, `validTo = new.validFrom − 1`, cùng transaction | `PriceListLifecycleService` | Integration: kiểm tra 2 dòng sau commit; scheduler kích hoạt sau ngày |
| PRC-05 | `usedInBilling` ⇒ không update/cancel; không tạo version có `validFrom ≤ billedThrough` | Domain guard | Unit + integration với Billing fake gọi `markUsed` |
| PRC-06 | Rejected → Draft giữ id, `revisionNumber+1`; Contract thì không | Domain | Unit |
| FR-P05 | Dòng bảng giá: dịch vụ tồn tại, active, `uom` = uom catalog, thuộc nhóm `serviceType` | `PriceListLineValidator` (application) | Unit với catalog fake |
| PL-X1 | Tối đa 1 version mới đang Draft/Submitted cho mỗi chuỗi | Partial unique `uq_pl_one_pending` | Integration |
| PL-X2 | Bảng giá CONTRACT: hiệu lực phải nằm trong hiệu lực hợp đồng (nếu hợp đồng có `effectiveTo`) | Application (qua `ContractQuery`) | Unit |
| PL-X3 | Submit cần ≥ 1 dòng; đơn giá ≥ 0; `minQty ≥ 0` | Domain + CHECK | Unit |
| PL-X4 | Context vars cho workflow: `scope`, `serviceType`, `maxDeltaPct` (giảm giá lớn nhất so với version trước) – cho phép định nghĩa "giảm > 10% cần thêm bước BGĐ" | `PriceListApprovableHandler.contextVars` | Unit |

---

## 9. Đồng thời, bảo mật, hiệu năng

**Đồng thời**
- `@Version` trên `PriceList` cho sửa Draft (PUT có `If-Match`) → 409 `SYS_CONCURRENT_MODIFICATION`.
- Supersede & `markUsed`: `SELECT … FOR UPDATE` (`@Lock(PESSIMISTIC_WRITE)`) các bảng giá liên quan theo **thứ tự id tăng dần** để tránh deadlock khi Billing và việc duyệt version chạy cùng lúc.
- Race giữa `markUsed` (Billing) và duyệt version mới hồi tố: cả hai khóa bản cũ; duyệt kiểm tra `billedThrough` sau khi đã có khóa.
- Chồng lấn: EXCLUDE deferred là tuyến phòng thủ cuối (QĐ-08).

**Bảo mật**
- Scope phòng ban: KD chỉ thấy/sửa bảng giá CONTRACT/CUSTOMER của khách hàng thuộc phòng mình; GLOBAL/SERVICE_GROUP cần `Pricing.ManageStandard`.
- Chỉ người tạo (owner) hoặc cùng phòng có `Pricing.Create` mới sửa Draft; Admin hệ thống không có quyền duyệt (SoD).
- API `resolve` trả giá → yêu cầu `Pricing.Read` (Kế toán, KD, BGĐ).

**Hiệu năng**
- Resolver: 1 query nạp candidates cho toàn bộ dịch vụ của hợp đồng (≤ vài chục bảng giá), tính trong bộ nhớ – O(S × C log C). Mục tiêu < 50 ms cho 50 dịch vụ.
- Index `ix_pl_resolve` (partial) phục vụ đúng truy vấn candidates.
- Danh sách bảng giá phân trang < 500 ms với 100k bản ghi (NFR-06).

---

## 10. Cấu trúc package & class chính

```
com.portflow.pricing
├── api/
│   ├── ServiceCatalogQuery.java
│   ├── PricingResolverFacade.java          (resolve, markUsed)
│   ├── PriceListReadApi.java               (cho AI, Customer overview)
│   ├── dto/ PriceSegmentDto, ResolutionResultDto, ServiceInfo, PriceRef
│   └── events/ PriceListEffective, PriceListSuperseded, PriceListExpired, PriceListExpiringSoon, ...
├── domain/
│   ├── catalog/ ServiceGroup, ServiceItem, Uom
│   ├── pricelist/ PriceList, PriceListLine, PriceScope, PriceListStatus, PriceListTransitions
│   └── resolver/ PricingResolver, ResolveRequest, PriceListSnapshot, PriceSegment, PriceGap, ResolutionResult
├── application/
│   ├── CatalogCommandService, PriceListCommandService, PriceListLifecycleService
│   ├── PriceListApprovableHandler          (implements workflow.api.ApprovableDocumentHandler)
│   ├── AddendumPriceChangeListener
│   ├── PriceListLineValidator, PriceListAuthorization
│   └── query/ PriceListQueryService, PriceListCompareService, PriceListCandidateQuery
├── infrastructure/
│   ├── jpa/ PriceListRepository, ServiceRepository, ...
│   └── PricingExceptionTranslator          (23P01 → PRC_OVERLAP)
└── web/ ServiceCatalogController, PriceListController, PriceResolveController
```

```java
public interface ServiceCatalogQuery {
    Optional<ServiceInfo> byCode(String serviceCode);              // code, name, groupCode, uom, taxRate, mandatoryDefault, active
    Map<String, ServiceInfo> byCodes(Collection<String> codes);
    Uom uomOf(String serviceCode);
    List<ServiceInfo> mandatoryServices();
}

public interface PricingResolverFacade {
    /** Thuần đọc. Không ném lỗi khi thiếu giá — trả gaps để caller quyết định. */
    ResolutionResultDto resolve(UUID contractId, Set<String> serviceCodes, DateRange period);
    /** Gọi trong transaction của Billing khi tạo bảng thanh toán (PRC-05). Khóa các bảng giá theo id tăng dần. */
    void markUsed(Collection<UUID> priceListIds, LocalDate billedThrough);
}

public record PriceSegment(String serviceCode, DateRange range, Money unitPrice, Uom uom, BigDecimal minQty,
                           UUID priceListId, int priceListVersion, PriceScope scope, UUID sourceAddendumId) {}
public record PriceGap(String serviceCode, DateRange range) {}
public record ResolutionResult(List<PriceSegment> segments, List<PriceGap> gaps) {}

public final class PricingResolver {                                 // không annotation Spring
    public ResolutionResult resolve(ResolveRequest request) { ... }
}
```

---

## 11. Test plan & tiêu chí nghiệm thu

### 11.1 Unit test PricingResolver (bảng tham số hoá – `@ParameterizedTest @CsvFileSource`)

| # | Tình huống | Kỳ | Dữ liệu | Kỳ vọng |
|---|---|---|---|---|
| R01 | Chỉ có GLOBAL | 10/2026 | G=120k | 1 đoạn cả tháng, 120k, GLOBAL |
| R02 | CONTRACT ưu tiên hơn CUSTOMER & GLOBAL | 10/2026 | K=90k, C=100k, G=120k | 1 đoạn 90k CONTRACT |
| R03 | CONTRACT không có dòng cho dịch vụ → fallback CUSTOMER | 10/2026 | K (không có X), C có X=100k | 100k CUSTOMER |
| R04 | Phụ lục giữa kỳ (ngày 15) | 10/2026 | K1 90k đến 14/10, K2 80k từ 15/10 | 2 đoạn: 01–14 = 90k, 15–31 = 80k |
| R05 | CONTRACT bắt đầu giữa kỳ, trước đó fallback CUSTOMER | 10/2026 | K từ 10/10, C cả tháng | 01–09 C, 10–31 K |
| R06 | SERVICE_GROUP hết hạn giữa kỳ → GLOBAL | 10/2026 | SG đến 20/10, G cả tháng | 01–20 SG, 21–31 G |
| R07 | Không có giá phần đầu kỳ | 10/2026 | K từ 05/10, không có level khác | gap 01–04, đoạn 05–31 |
| R08 | Không có giá nào | 10/2026 | – | gaps cả tháng, segments rỗng |
| R09 | Bản SUPERSEDED vẫn được dùng cho quá khứ | 09/2026 (tính lại) | K1 SUPERSEDED (đến 14/10), K2 EFFECTIVE | 1 đoạn K1 |
| R10 | Bỏ qua DRAFT/SUBMITTED/APPROVED-chưa-hiệu-lực | 10/2026 | K Approved từ 01/11, C cả tháng | C cả tháng |
| R11 | Gộp đoạn liền kề cùng priceListId | 10/2026 | K cả tháng, SG đổi version giữa tháng (không ảnh hưởng vì K thắng) | 1 đoạn (không bị cắt dư) |
| R12 | Kỳ 1 ngày | 31/10/2026 | K1 đến 30/10, K2 từ 31/10 | 1 đoạn K2 |
| R13 | `validTo` null (vô hạn) | 10/2026 | K từ 2025 | 1 đoạn |
| R14 | Hai list cùng level phủ cùng ngày (dữ liệu hỏng) | – | K, K' chồng | `IllegalStateException` |
| R15 | Nhiều dịch vụ, mỗi dịch vụ một nguồn khác nhau | 10/2026 | như ví dụ §3.5 | đúng 5 đoạn như bảng |

### 11.2 Unit test khác
- Bảng chuyển tiếp: mọi cặp (from, to) hợp lệ/không hợp lệ – tự sinh từ ma trận §3.3.
- `createNewVersion`: copy đủ dòng, version+1, chặn khi không phải bản mới nhất / ngày không hợp lệ / hồi tố đã billing.
- `revise` (PRC-06) tăng `revisionNumber`, giữ id.
- `PriceListLineValidator`: uom lệch, dịch vụ ngưng, sai nhóm, trùng dòng.

### 11.3 Integration test (Testcontainers PostgreSQL)
- I01 EXCLUDE: chèn 2 bảng giá EFFECTIVE chồng (kể cả GLOBAL với scope_id NULL) → 23P01 → `PRC_OVERLAP`.
- I02 Supersede trong 1 transaction không vi phạm (nhờ DEFERRED), bất kể thứ tự flush.
- I03 Hai thread duyệt 2 bảng giá chồng ngày → đúng 1 thành công, bên kia 409 + step workflow vẫn Pending.
- I04 `markUsed` → PUT bảng giá đó trả `PRC_USED_IN_BILLING`; new-version với `validFrom ≤ billedThrough` → `PRC_RETROACTIVE_BILLED`.
- I05 `AddendumEffective` gửi 2 lần (cùng eventId) → chỉ tạo 1 version.
- I06 Luồng submit → workflow fake approve → EFFECTIVE ngay (validFrom ≤ today) hoặc APPROVED (tương lai) rồi job F11 kích hoạt với `BusinessClock` giả.
- I07 Golden dataset (`src/test/resources/golden/pricing/*.csv` – BA chốt bằng Excel): input bảng giá + kỳ → output segments, so khớp 100%.
- I08 403: KD phòng khác sửa bảng giá; Admin gọi submit.

### 11.4 Tiêu chí nghiệm thu (Given/When/Then)

- **AC-1 (PRC-03)** Given bảng giá CONTRACT HĐ-001/STORAGE v1 Effective từ 01/03/2026 vô hạn, When KD tạo *bảng giá mới* (không phải version) cùng scope từ 01/11/2026 và gửi duyệt đến bước cuối, Then duyệt thất bại với 409 `PRC_OVERLAP` và gợi ý "hãy tạo version mới từ BG-…".
- **AC-2 (PRC-04)** Given v1 Effective, When v2 (validFrom 15/10) được duyệt ngày 10/10, Then v1 có `validTo=14/10`, vẫn EFFECTIVE; ngày 15/10 scheduler chuyển v2 EFFECTIVE và v1 SUPERSEDED, phát 2 event.
- **AC-3 (FR-A03)** Given phụ lục đổi giá lưu bãi hiệu lực 15/10, When gọi `/price-lists/resolve` cho tháng 10, Then nhận 2 đoạn đúng như §3.5.
- **AC-4 (PRC-05)** Given bảng giá đã dùng cho bảng thanh toán tháng 10, When KD tạo version mới hiệu lực 20/10, Then 409 `PRC_RETROACTIVE_BILLED`.
- **AC-5 (PRC-06)** Given bảng giá bị Reject, When KD bấm revise, Then cùng id, status DRAFT, `revisionNumber` tăng 1, lịch sử workflow cũ vẫn xem được.
- **AC-6 (FR-P05)** Given dịch vụ LIFT-CONT20 uom CONT20, When thêm dòng uom TEU, Then 422 `PRC_LINE_UOM_MISMATCH`.

---

## 12. Task breakdown

| ID | Mô tả | SP | Sprint | Người | Phụ thuộc |
|---|---|---|---|---|---|
| F05-T01 | Migration catalog + entity `ServiceGroup`, `ServiceItem`, API CRUD + deactivate | 3 | S1 | BE5 | F00 base |
| F05-T02 | `ServiceCatalogQuery` (api) + seed danh mục mẫu (≥ 12 dịch vụ, 4 nhóm) | 1 | S1 | BE5 | T01 |
| F05-T03 | Migration price_list (EXCLUDE deferred, scope_key, CHECK) + `PriceList` aggregate + transitions + unit test | 3 | S1 | BE5 | F00 |
| F05-T04 | API CRUD Draft, replace lines, `PriceListLineValidator`, `overlap-check`, translator 23P01 | 3 | S1 | BE5 | T03 |
| F05-T05 | `PriceListApprovableHandler` + submit/revise/cancel qua `WorkflowService` | 3 | S2 | BE5 | F03 SPI |
| F05-T06 | `createNewVersion`, supersede/cắt validTo trong `onApproved`, API new-version/versions | 3 | S2 | BE5 | T05 |
| F05-T07 | `PriceListLifecycleService` (activate/expire/supersede theo ngày, ExpiringSoon) – F11 gọi | 2 | S2 | BE5 | T06 |
| F05-T08 | `PricingResolver` domain thuần + 15 test case §11.1 | 5 | S3 | BE5 (+BE6 review) | T03 |
| F05-T09 | `PricingResolverFacade` + candidate query + API `/resolve` | 2 | S3 | BE5 | T08, F04 `ContractQuery` |
| F05-T10 | `markUsed` + `billedThrough` + chặn hồi tố (PRC-05) | 2 | S4 | BE5 | F07 tích hợp |
| F05-T11 | `AddendumPriceChangeListener` (inbox idempotent) | 3 | S4 | BE5 | F04 `AddendumEffective` |
| F05-T12 | API compare versions | 2 | S4 | BE5 | T06 |
| F05-T13 | Golden dataset + integration test đồng thời (I01–I08) | 3 | S4 | BE5 + BE6 | T08–T11 |
| F05-T14 | Tối ưu index, đo NFR-06, export OpenAPI | 1 | S5 | BE5 | – |

Tổng ≈ 36 SP.

---

## 13. Rủi ro & lưu ý triển khai

| Rủi ro / lưu ý | Biện pháp |
|---|---|
| **NULL trong EXCLUDE**: hai bảng GLOBAL không bị chặn nếu dùng `scope_id` trực tiếp | Cột sinh `scope_key` với sentinel UUID-zero (§4.2) – có integration test riêng (I01) |
| **Thứ tự flush trong supersede**: Hibernate không đảm bảo UPDATE bản cũ trước bản mới → constraint immediate sẽ nổ giả | Constraint `DEFERRABLE INITIALLY DEFERRED`. Đánh đổi: lỗi xuất hiện ở commit, cần translator unwrap đúng tầng |
| Lỗi deferred nổ ở commit làm rollback cả bước workflow | Domain pre-check trước (thông báo thân thiện), EXCLUDE chỉ bắt race hiếm gặp |
| Resolver bỏ sót bản SUPERSEDED → tính lại kỳ cũ sai giá | Test R09; review checklist "status filter" |
| Phụ lục hồi tố khi kỳ đã lập bảng thanh toán | `PRC_RETROACTIVE_BILLED` + thông báo, hướng sang hồ sơ điều chỉnh (PAY-05) |
| Hiểu khác về ưu tiên ServiceGroup/Global (Q1) | Chốt với giảng viên tuần 1; thứ tự level là cấu hình `pricing.resolver.priority` để đổi không sửa code |
| Phụ lục được "duyệt hộ" (bỏ qua workflow bảng giá) | Ghi rõ trong audit `approvedVia=ADDENDUM`, nêu khi demo – phụ lục đã qua workflow riêng (FR-A02) |
| Đổi tên dịch vụ làm sai chứng từ cũ | Billing snapshot `service_name_snapshot` (QĐ-12); catalog không cho đổi uom khi đã dùng |
