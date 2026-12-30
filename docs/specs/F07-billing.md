# F07 — Bảng thanh toán (Billing)

> **Cập nhật:** 24/12/2026 · **Nền code:** `.NET 10` (`PortFlow.Billing`) + `React 19 / TypeScript` (`src/features/billing`), đồng bộ đầy đủ với F01–F11.
> **Công nghệ:** ASP.NET Core/C#, PostgreSQL, React/TypeScript.
> Tài liệu mô tả nghiệp vụ, DB và luồng xử lý theo code hiện tại; phân biệt yêu cầu đề bài, quyết định thiết kế và giới hạn triển khai.

## Mục lục

1. Mục tiêu và phạm vi
2. Vai trò và tích hợp
3. Quy tắc nghiệp vụ
4. Tính tiền và snapshot
5. Trạng thái
6. Database và ERD
7. Thành phần xử lý
8. Sequence diagram
9. API và phân quyền
10. Giao diện và PDF
11. Transaction, đồng thời và truy vết
12. Chạy và nghiệm thu
13. Giới hạn hiện tại
14. Mã nguồn tham chiếu

## 1. Mục tiêu và phạm vi

F07 giúp Kế toán lập bảng thanh toán từ **hợp đồng còn hiệu lực, giá phù hợp theo ngày và sản lượng đã xác nhận**; đối soát, trình duyệt, ký điện tử và phát hành. Giá, thuế và các dòng phí được chụp lại để thay đổi bảng giá sau này không tự làm thay đổi chứng từ cũ.

Nguồn yêu cầu: đề **QTKD_DATH (1).pdf**, mục 3, 4.6–4.10, 5.3–5.5. PAY-01…PAY-07 là mã trong đề. Khóa kỳ, CREDIT/DEBIT và cách sửa nguồn/tính lại là lựa chọn triển khai của nhóm.

| Trong phạm vi hiện có                      | Không đồng nghĩa đã có                                     |
| ------------------------------------------ | ---------------------------------------------------------- |
| Lập/tính, danh sách, chi tiết bảng         | Thu tiền, phân bổ thanh toán, sổ công nợ đầy đủ            |
| Ghi nhận sai lệch và tính lại trước duyệt  | Kế toán nhập đơn giá hoặc khoản cộng/trừ tùy ý             |
| Đối soát, F03, F08, PDF, phát hành         | Chữ ký số pháp lý hoặc hóa đơn điện tử                     |
| Điều chỉnh theo dòng gốc, audit, thông báo | Mọi loại điều chỉnh giá/thuế hồi tố; ticket giao sửa nguồn |

## 2. Vai trò và tích hợp

### 2.1 Vai trò

| Vai trò                        | Trách nhiệm                                                                          |
| ------------------------------ | ------------------------------------------------------------------------------------ |
| Kế toán                        | Lập, đối chiếu, ghi nhận sai lệch, tính lại, đối soát, trình và phát hành theo quyền |
| Khai thác                      | Sửa/xác nhận sản lượng, khóa/mở lại kỳ trong F06 theo quyền                          |
| Bộ phận phụ trách giá/hợp đồng | Xử lý giá, điều khoản, phiên bản/phụ lục ở F05/F04                                   |
| Người duyệt                    | Chỉ xử lý bước F03 giao; có role thôi chưa đủ                                        |
| Người ký                       | Được chụp vào phiên F08; Billing hiện lấy DIRECTOR đang hoạt động                    |
| Quản trị                       | Cấu hình quyền/workflow/loại hồ sơ; xử lý phiên ký cần can thiệp                     |

Seed workflow hiện là **Kế toán trưởng → Ban Giám đốc**, không phải hai bước hard-code trong Billing. Người duyệt một bước và danh sách người ký là hai khái niệm riêng.

### 2.2 Cổng tích hợp

| Module  | Dữ liệu/cổng                                                 | Trách nhiệm của Billing                                            |
| ------- | ------------------------------------------------------------ | ------------------------------------------------------------------ |
| F01     | Quyền, danh bạ, loại PAYMENT_SHEET                           | Kiểm quyền API; loại hồ sơ phải hoạt động và yêu cầu ký khi submit |
| F02/F04 | Khách hàng, hợp đồng ACTIVE, tiền tệ, dịch vụ, hiệu lực      | Kiểm kỳ/khách hàng/dịch vụ khi lập và tính lại                     |
| F02 ← F07 | IPaymentSheetQuery (`BillingCustomerQuery`)                | Cung cấp tổng quan, tổng ISSUED (trừ CREDIT, không cộng khác tiền tệ) và danh sách phân trang theo khách hàng |
| F05     | IPricingResolver, IPricingSnapshotService, catalog           | Dùng giá do resolver chọn, lưu snapshot và dấu vết sử dụng         |
| F06     | IVolumeQuery, IVolumePeriodGuard                             | Đọc CONFIRMED trong kỳ LOCKED; giữ kỳ khi trình bảng gốc           |
| F03     | IWorkflowService, IApprovableDocumentHandler                 | Gửi workflow, nhận callback trạng thái                             |
| F08     | ISigningService, ISignableDocumentHandler, IDocumentRenderer | Cung cấp PDF; kiểm phiên/tệp/hash và kết quả ký                    |
| F09/F10 | Outbox/listener, IAuditAppender                              | Thông báo và lưu vết nghiệp vụ/before/after                        |

Header/dịch vụ hợp đồng và tên khách hàng hiện còn đọc SQL trong BillingStore/BillingCreateOptionsController. Không mô tả chúng thành cổng F04 thuần túy đã hoàn chỉnh. Billing không sửa bảng nguồn F04/F05/F06 trực tiếp.

## 3. Quy tắc nghiệp vụ

### 3.1 Đối chiếu đề bài

| Rule   | Yêu cầu đề                                  | Triển khai hiện tại                                                    |
| ------ | ------------------------------------------- | ---------------------------------------------------------------------- |
| PAY-01 | Hợp đồng còn hiệu lực, giá phù hợp kỳ       | Lập/tính lại kiểm ACTIVE, ngày, dịch vụ, tiền tệ, UOM và đoạn giá      |
| PAY-02 | SL thuộc kỳ, đã xác nhận/đối soát           | Chỉ CONFIRMED trong LOCKED; kiểm hợp đồng, khách hàng, ngày, lockSeq   |
| PAY-03 | Lưu đơn giá thời điểm tính                  | Snapshot từng dòng + usage evidence F05                                |
| PAY-04 | Không submit tổng âm/thiếu dịch vụ bắt buộc | Kiểm dòng/tổng, SL không bỏ sót/tính trùng; chỉ submit từ RECONCILED   |
| PAY-05 | Approved/Signed không sửa trực tiếp         | Khóa sửa/tính lại; lập ADJUSTMENT tham chiếu gốc                       |
| PAY-06 | Chỉ gửi ký sau Approved                     | F08/Billing kiểm; tự gửi qua event duyệt cuối hoặc thao tác theo quyền |
| PAY-07 | Phản ánh ký lỗi/hủy                         | F08 giữ lỗi; bảng về APPROVED để xử lý lại                             |

### 3.2 Lập bảng gốc

- ORIGINAL không có hướng điều chỉnh hoặc tham chiếu bảng khác.
- Một hợp đồng/kỳ chỉ có một bảng gốc **chưa REJECTED**. Bảng từ chối vẫn giữ lịch sử; cho phép lập bảng gốc mới cho kỳ đó.
- Client gửi lựa chọn và dòng xem trước. Backend tính lại, đối chiếu mã dịch vụ, đoạn ngày, quantity, priceListId; không nhận đơn giá/thuế/tổng tiền làm nguồn sự thật.
- SL ngoài dịch vụ hợp đồng hoặc trước hiệu lực dịch vụ bị chặn. Không tự đổi UOM giữa CONT/TON/TRIP.
- Dịch vụ mandatory có dòng kể cả SL bằng 0. Chỉ tính tối thiểu nếu giá có minQty.

### 3.3 Chỉnh sửa trước duyệt

**Không chỉnh tiền tự do.** PATCH chỉnh manualDelta cũ trả lỗi. Cột manual_delta/manual_reason được giữ để tương thích dữ liệu cũ.

1. Kế toán **Ghi nhận sai lệch**, nhập nội dung/căn cứ tối thiểu 10 ký tự; nên nêu sai sản lượng hay giá và bộ phận cần xử lý.
2. Ghi nhận nằm trong audit, **chưa tự gửi ticket/thông báo giao việc**. Người dùng liên hệ bộ phận phụ trách.
3. Sai SL sửa ở F06 rồi xác nhận/khóa lại; sai giá/điều khoản xử lý F05/F04 theo quy trình tương ứng.
4. Mở **Tính lại bảng thanh toán** để xem kết quả tính thử và **Tổng dự kiến**. Mở hộp thoại chưa thay đổi bảng.
5. Khi xác nhận, backend đọc lại nguồn, capture giá mới, thay dòng/tổng, cập nhật lockSeq; lưu trước/sau và usage ID mới trong audit.
6. Bảng về CALCULATED, bỏ xác nhận đối soát. Phải đối soát lại; yêu cầu sai lệch chưa kết thúc bằng tính lại sẽ chặn đối soát cả ở **backend (`PAY_INVALID_STATE`)** lẫn **giao diện** (nút `Xác nhận đối soát` bị khóa `disabled` kèm tooltip giải thích cho tới khi `Tính lại bảng thanh toán` hoàn tất).

Chỉ ORIGINAL ở CALCULATED/RECONCILED/REVISION được thực hiện. expectedVersion chống ghi đè. Preview không khóa giữ giá: kết quả ghi nhận dựa trên nguồn tại thời điểm xác nhận.

### 3.4 Đối soát và duyệt

Đối soát Billing là Kế toán kiểm bảng gồm SL, giá, thuế và tổng; khác với Khai thác xác nhận SL ở F06. Hệ thống kiểm điều kiện dữ liệu, không thay con người đối chiếu hồ sơ.

- Reconcile cho CALCULATED/REVISION; backend cũng chấp nhận đối soát lại RECONCILED.
- Submit chỉ RECONCILED; PAYMENT_SHEET phải hoạt động và yêu cầu ký.
- Bảng gốc giữ kỳ F06 bằng sheetId + expectedLockSeq, ngăn mở lại khi duyệt.
- F03 kiểm assignee, role, step, version; không cho người gửi tự duyệt/nhảy bước theo cơ chế F03.
- Trả sửa → REVISION; từ chối kết thúc → REJECTED. Cấu hình BACK_TO_SUBMITTER có thể biến thao tác từ chối thành trả sửa; không coi hai kết quả là một.
- Trả sửa/từ chối nhả hold bảng gốc. Resubmit dùng cùng instance, tăng round; F03 hiện yêu cầu người gửi cũ gửi lại.
- REJECTED không cho sửa/gửi lại trực tiếp trong Billing.

### 3.5 Điều chỉnh sau duyệt/ký

| Thuộc tính    | Quy tắc                                                                |
| ------------- | ---------------------------------------------------------------------- |
| Loại          | ADJUSTMENT, tham chiếu bảng ORIGINAL                                   |
| Gốc được chọn | APPROVED/SIGNED/ISSUED; không tạo mới khi SIGNING                      |
| Hướng         | CREDIT giảm, DEBIT tăng; số tiền lưu không âm                          |
| Căn cứ        | Reason tối thiểu 10 ký tự, lưu audit                                   |
| Dòng          | Tham chiếu đúng dòng gốc; không lặp dòng gốc trong một bảng điều chỉnh |
| Quantity      | Dương, tối đa 3 số lẻ; lấy giá/thuế snapshot gốc                       |
| CREDIT        | Tổng giảm gồm thuế không vượt phần giá trị dòng gốc còn lại            |
| Giữ chỗ       | Tính cả CREDIT khác chưa REJECTED, kể cả chưa duyệt                    |
| Quy trình     | Đối soát, workflow, ký, phát hành riêng; không đổi gốc                 |

Ví dụ gốc 16.092.000, CREDIT đã phát hành 1.026.000 thì giá trị chứng từ sau điều chỉnh là 15.066.000 VND. Đây không phải số dư công nợ thực thu và chưa phải chức năng sổ công nợ của app.

## 4. Tính tiền và snapshot

### 4.1 Công thức

```text
actualQuantity = SUM(SL CONFIRMED phát sinh trong đoạn giá)
billedQuantity = MAX(actualQuantity, minQty)
autoAmount     = Round(billedQuantity × unitPrice, 2, AwayFromZero)
amount         = autoAmount                    // delta = 0 trong luồng hiện tại
taxAmount      = Round(amount × taxRateSnapshot, 2, AwayFromZero)
subtotal       = SUM(amount)
taxTotal       = SUM(taxAmount)
grandTotal     = subtotal + taxTotal
```

BillingMath còn hỗ trợ delta để tương thích, nhưng API chỉnh tay bị chặn. Schema cũ giữ `amount = auto_amount + manual_delta`. Quantity numeric(20,3), tiền numeric(20,2), thuế dòng numeric(7,5). Schema chấp nhận VND/USD; không cộng khác loại tiền.

### 4.2 Giá thay đổi giữa kỳ

| Đoạn giá   |  SL |       Giá | Thành tiền |
| ---------- | --: | --------: | ---------: |
| Ngày 01–15 |   4 |   950.000 |  3.800.000 |
| Ngày 16–31 |   6 | 1.000.000 |  6.000.000 |

Không lấy giá cuối kỳ nhân cả 10 đơn vị. F05 quyết định phạm vi/phiên bản ưu tiên; Billing phân SL theo ngày. Code hiện áp dụng minQty **trên từng đoạn giá**.

### 4.3 Ví dụ đã test tay

Sao Mai, PS-202612-00001, kỳ 01–31/12/2026:

| Dịch vụ         | SL tính phí |   Đơn giá |     Thành tiền |       Thuế 8% |
| --------------- | ----------: | --------: | -------------: | ------------: |
| CONT40_HANDLING |   10 CONT40 |   950.000 |      9.500.000 |       760.000 |
| TRUCK-TRIP      |      3 TRIP | 1.800.000 |      5.400.000 |       432.000 |
| **Tổng**        |             |           | **14.900.000** | **1.192.000** |

**Tổng thanh toán 16.092.000 VND.** Đây là dữ liệu thử, không phải chứng từ kinh doanh thực tế.

## 5. Trạng thái

### 5.1 Bảng thanh toán

| Mã           | Ý nghĩa          | Thao tác tiếp                             |
| ------------ | ---------------- | ----------------------------------------- |
| CALCULATED   | Đã tính          | Sai lệch/tính lại bảng gốc; đối soát      |
| RECONCILED   | Đã đối soát      | Trình duyệt; tính lại sẽ hủy đối soát     |
| SUBMITTED    | Đã gửi F03       | Trung gian khi engine mở bước             |
| UNDER_REVIEW | Đang duyệt       | Assignee xử lý qua F03                    |
| REVISION     | Yêu cầu sửa      | Sửa/tính lại nếu cần, đối soát và gửi lại |
| REJECTED     | Từ chối kết thúc | Giữ lịch sử, không sửa trực tiếp          |
| APPROVED     | Đã duyệt         | F08 tự tạo phiên hoặc gửi ký theo quyền   |
| SIGNING      | Đang xử lý ký    | Theo dõi phiên F08                        |
| SIGNED       | Đã ký            | Phát hành                                 |
| ISSUED       | Đã phát hành     | Tra cứu/tải tệp; điều chỉnh nếu cần       |

```mermaid
stateDiagram-v2
    [*] --> CALCULATED: Lập bảng
    CALCULATED --> CALCULATED: Ghi nhận sai lệch / tính lại
    CALCULATED --> RECONCILED: Đối soát
    RECONCILED --> CALCULATED: Ghi nhận sai lệch / tính lại
    RECONCILED --> SUBMITTED: Trình duyệt
    SUBMITTED --> UNDER_REVIEW: Mở bước
    UNDER_REVIEW --> UNDER_REVIEW: Bước kế tiếp
    UNDER_REVIEW --> REVISION: Trả sửa
    UNDER_REVIEW --> REJECTED: Từ chối kết thúc
    REVISION --> CALCULATED: Ghi nhận sai lệch / tính lại
    REVISION --> RECONCILED: Đối soát lại
    UNDER_REVIEW --> APPROVED: Duyệt cuối
    SUBMITTED --> APPROVED: Không còn bước áp dụng
    APPROVED --> SIGNING: Tạo phiên ký
    SIGNING --> APPROVED: Ký lỗi / hủy / hết hạn
    SIGNING --> SIGNED: Có bằng chứng ký
    SIGNED --> ISSUED: Phát hành
    REJECTED --> [*]
    ISSUED --> [*]
```

Tạo adjustment là hồ sơ mới, không đổi trạng thái gốc. Đường SUBMITTED → APPROVED tùy cấu hình workflow, không phải API cho người dùng bỏ qua duyệt.

### 5.2 Phiên F08

F08 giữ PENDING_SEND, SENDING, IN_PROGRESS, PENDING_MANUAL_RETRY, SIGNED, FAILED, CANCELLED, EXPIRED riêng với trạng thái bảng.

- Lỗi/hủy/hết hạn: bảng về APPROVED, lịch sử phiên giữ nguyên.
- PENDING_MANUAL_RETRY: bảng có thể vẫn SIGNING; quản trị dùng retry F08.
- Người ký được chụp vào phiên; thay danh bạ không sửa lại danh sách phiên cũ.
- Callback không thuộc phiên hiện tại không ghi đè bảng.

## 6. Database và ERD

### 6.1 Schema thực tế

Migration: [billing_init.sql](../../backend/db/migration/V2026_10_28_1000__billing_init.sql).

Có **3 bảng chính**. Không có billing.line_change trong migration này. billing.demo_period/demo_volume/demo_signing_session thuộc demo cũ, không phải nguồn luồng hiện tại.

```mermaid
erDiagram
    PAYMENT_SHEET ||--o{ PAYMENT_SHEET_LINE : contains
    PAYMENT_SHEET o|--o{ PAYMENT_SHEET : adjusts_sheet_id
    PAYMENT_SHEET_LINE o|--o{ PAYMENT_SHEET_LINE : adjusts_line_id
    PAYMENT_SHEET {
        uuid id PK
        text number UK
        text kind
        text adjustment_effect
        uuid adjusts_sheet_id FK
        uuid contract_id
        uuid customer_id
        uuid period_id
        date period_from
        date period_to
        int volume_lock_seq
        text currency
        text status
        decimal subtotal
        decimal tax_total
        decimal grand_total
        uuid workflow_instance_id
        uuid signing_session_id
        uuid signed_file_id
        uuid reconciled_by
        timestamptz reconciled_at
        uuid issued_by
        timestamptz issued_at
        uuid created_by
        timestamptz created_at
        uuid updated_by
        timestamptz updated_at
        bigint version
    }
    PAYMENT_SHEET_LINE {
        uuid id PK
        uuid sheet_id FK
        int line_no
        text service_code
        text service_name_snapshot
        text uom_snapshot
        date segment_from
        date segment_to
        decimal actual_quantity
        decimal billed_quantity
        decimal unit_price_snapshot
        uuid price_list_id
        int price_list_version
        decimal auto_amount
        decimal manual_delta
        text manual_reason
        decimal amount
        decimal tax_rate_snapshot
        decimal tax_amount
        boolean mandatory
        uuid adjusts_line_id FK
    }
    SHEET_NUMBER_COUNTER {
        text kind PK
        char year_month PK
        bigint last_seq
    }
```

Counter độc lập, PK ghép `(kind,year_month)`, không có FK từ sheet sang counter. Adjustment mới tạo có 0 dòng; đối soát/submit chặn bảng rỗng.

### 6.2 Ý nghĩa các nhóm trường

| Nhóm        | Trường chính                                             | Ý nghĩa                                          |
| ----------- | -------------------------------------------------------- | ------------------------------------------------ |
| Định danh   | id, number                                               | UUID và số chứng từ duy nhất                     |
| Loại        | kind, adjustment_effect, adjusts_sheet_id                | ORIGINAL/ADJUSTMENT; CREDIT/DEBIT cho điều chỉnh |
| Nguồn       | contract_id, customer_id, period_id, volume_lock_seq     | Hợp đồng, KH, kỳ và lần khóa đã dùng             |
| Tiền        | subtotal, tax_total, grand_total, currency               | Tổng dòng cùng loại tiền                         |
| Quy trình   | workflow_instance_id, signing_session_id, signed_file_id | Duyệt, phiên gần nhất, tệp ký                    |
| Kiểm soát   | reconciled_by/at, issued_by/at, version                  | Mốc nghiệp vụ và version chống ghi đè            |
| Dòng        | actual_quantity, billed_quantity, segment_from/to        | SL thực/tính phí và đoạn ngày                    |
| Snapshot    | name, UOM, price, price version, tax rate                | Dữ liệu chụp dùng cho lịch sử/chứng từ           |
| Tham chiếu  | adjusts_line_id                                          | Dòng gốc bất biến                                |
| Tương thích | manual_delta, manual_reason                              | Cột cũ, không có quyền chỉnh trực tiếp           |

### 6.3 Quan hệ liên module

```mermaid
flowchart LR
    C["F04 contract.contract"] -. "contract_id" .-> S["billing.payment_sheet"]
    K["F02 customer.customer"] -. "customer_id" .-> S
    V["F06 volume_period"] -. "period_id / lockSeq" .-> S
    W["F03 workflow_instance"] -. "workflow_instance_id" .-> S
    E["F08 signing_session"] -. "signing_session_id" .-> S
    F["shared.attachment"] -. "signed_file_id" .-> S
    S --> L["billing.payment_sheet_line"]
    P["F05 price_list"] -. "price_list_id / version" .-> L
    A["audit.audit_entry"] -. "root_type / root_id" .-> S
    U["F05 price_usage / segments"] -. "usage evidence" .-> S
```

Nét đứt là liên hệ logic, **không khẳng định có FK PostgreSQL**. Migration Billing chỉ có FK nội bộ sheet_id, adjusts_sheet_id, adjusts_line_id. Usage F05 ban đầu dùng ID bảng; tính lại tạo usage ID mới và lưu trong audit, giữ evidence cũ.

### 6.4 Ràng buộc

| Ràng buộc/index                | Ý nghĩa                                                                 |
| ------------------------------ | ----------------------------------------------------------------------- |
| uq_billing_original_period     | Unique contract_id/period_id khi ORIGINAL và khác REJECTED              |
| number UNIQUE                  | Không trùng số chứng từ                                                 |
| uq_billing_line_no             | Không trùng thứ tự dòng cùng bảng                                       |
| ck_billing_period / line_dates | Từ ngày không sau đến ngày                                              |
| ck_billing_amount              | Tổng không âm; grand_total = subtotal + tax_total                       |
| ck_billing_adjustment          | ORIGINAL không tham chiếu; ADJUSTMENT có hướng/tham chiếu khác chính nó |
| ck_billing_line_amount         | amount = auto_amount + manual_delta                                     |
| ck_billing_line_reason         | Delta cũ khác 0 cần lý do >=10 ký tự                                    |
| ck_billing_line_source         | Có price_list_id hoặc adjusts_line_id                                   |
| Index contract/status/adjusts  | Tra cứu hợp đồng/trạng thái/bảng điều chỉnh                             |

Số gốc `PS-yyyyMM-00001`, điều chỉnh `PSA-yyyyMM-00001`; tháng theo đầu kỳ. Counter tăng bằng UPSERT trong transaction, không lấy MAX(number)+1.

## 7. Thành phần xử lý

```mermaid
classDiagram
    class PaymentSheetsController {
        Create()
        Recalculate()
        Reconcile()
        Submit()
        Adjustment()
        Issue()
        Pdf()
    }
    class BillingService {
        CreateAsync()
        CorrectAsync()
        ReconcileAsync()
        SubmitAsync()
        WorkflowAsync()
        SigningCallbackAsync()
        AdjustmentAsync()
        AddAdjustmentLineAsync()
        IssueAsync()
    }
    class BillingStore {
        LockAsync()
        SaveAsync()
        ReplaceLinesAsync()
        ReservedCreditAsync()
    }
    class BillingApprovalHandler {
        OnStepStartedAsync()
        OnApprovedAsync()
        OnRejectedAsync()
        OnRevisionRequestedAsync()
    }
    class BillingSigningHandler {
        LoadForSigningAsync()
        OnSigningStartedAsync()
        OnSignedAsync()
        OnSigningFailedAsync()
    }
    class BillingDocumentRenderer {
        RenderAsync()
    }
    class BillingCustomerQuery {
        OverviewByCustomerAsync()
        ListByCustomerAsync()
    }
    PaymentSheetsController --> BillingService
    PaymentSheetsController --> BillingDocumentRenderer
    BillingService --> BillingStore
    BillingApprovalHandler --> BillingService
    BillingSigningHandler --> BillingService
    BillingDocumentRenderer --> BillingStore
```

Handler/renderer/listener hiện khai báo trong BillingModule.cs; `BillingCustomerQuery` (implement `IPaymentSheetQuery` cho F02 Customer) tách riêng tại `BillingCustomerQuery.cs`. F03 gọi BillingApprovalHandler; F08 gọi BillingSigningHandler và renderer theo loại PAYMENT_SHEET.

## 8. Sequence diagram

Participant F03/F05/F06/F08 là module, không phải phòng ban. PostgreSQL dùng chung qua DbSession/ITransactionRunner; EF và Dapper tham gia transaction tương ứng. Không giữ transaction chờ con người duyệt hoặc chờ nhà cung cấp ký.

### 8.1 Xem trước và lập bảng

```mermaid
sequenceDiagram
    actor KT as Kế toán
    participant UI as Billing UI
    participant B as Billing
    participant V as F06 Volume
    participant P as F05 Pricing
    participant DB as PostgreSQL
    KT->>UI: Chọn hợp đồng và kỳ
    UI->>B: GET create-options
    B->>V: GetLockedPeriod + AggregateDaily
    B->>P: ResolveAsync + catalog
    B-->>UI: Các dòng xem trước
    Note over UI,DB: Chưa lưu bảng hoặc đánh dấu dùng giá chỉ vì xem trước
    KT->>UI: Lưu bảng tính
    UI->>B: POST + Idempotency-Key
    B->>DB: BEGIN
    B->>V: Đọc và khóa chia sẻ kỳ LOCKED
    B->>DB: Kiểm hợp đồng, dịch vụ, hiệu lực
    B->>P: CaptureAsync trong transaction
    P->>DB: Snapshot, khóa giá, usage evidence
    B->>B: Tính tiền, đối chiếu dòng client gửi
    B->>DB: Sinh số, lưu bảng/dòng, audit
    alt Hợp lệ
        B->>DB: COMMIT
        B-->>UI: 201 CALCULATED
    else Sai dữ liệu hoặc trùng bảng
        B->>DB: ROLLBACK
        B-->>UI: Lỗi nghiệp vụ
    end
```

### 8.2 Ghi nhận sai lệch và tính lại

```mermaid
sequenceDiagram
    actor KT as Kế toán
    actor BP as Bộ phận phụ trách
    participant UI as Billing UI
    participant B as Billing
    participant N as F04/F05/F06
    participant DB as PostgreSQL và audit
    KT->>UI: Ghi nhận sai lệch + căn cứ
    UI->>B: POST request-correction + expectedVersion
    B->>DB: Khóa bảng, kiểm loại/trạng thái/version
    B->>DB: CALCULATED, bỏ đối soát, audit yêu cầu
    Note over KT,BP: Liên hệ xử lý ngoài thao tác ghi nhận, chưa tự tạo ticket
    BP->>N: Sửa theo quyền, duyệt giá/phụ lục hoặc khóa lại kỳ
    KT->>UI: Mở Tính lại bảng thanh toán
    UI->>B: GET create-options để tính thử
    B->>N: Đọc nguồn hiện tại
    B-->>UI: Dòng mới và Tổng dự kiến
    Note over KT,DB: Chưa lưu, có thể Hủy
    KT->>UI: Nhập lý do và Xác nhận
    UI->>B: POST recalculate + expectedVersion
    B->>DB: BEGIN, khóa bảng, đọc số liệu cũ
    B->>N: Đọc lại kỳ khóa, capture giá mới
    B->>DB: Thay dòng, cập nhật tổng/lockSeq/version
    B->>DB: Audit before/after + PriceUsageId, bỏ đối soát
    B->>DB: COMMIT
    B-->>UI: CALCULATED, cần đối soát lại
```

### 8.3 Đối soát, trình và duyệt

```mermaid
sequenceDiagram
    actor KT as Kế toán
    actor ND as Người được giao duyệt
    participant B as Billing
    participant V as F06 Volume
    participant W as F03 Workflow
    participant DB as PostgreSQL và outbox
    KT->>B: Reconcile + expectedVersion
    B->>V: Kiểm kỳ, lockSeq, SL xác nhận
    B->>B: Kiểm dòng/tổng/mandatory/sai lệch còn mở
    B->>DB: RECONCILED, người/thời điểm, audit
    KT->>B: Submit + expectedVersion + Idempotency-Key
    B->>DB: BEGIN, khóa bảng
    B->>B: Validate lại, kiểm loại hồ sơ yêu cầu ký
    opt Bảng gốc
        B->>V: AcquireHold(periodId, sheetId, lockSeq)
    end
    B->>DB: SUBMITTED
    B->>W: StartAsync hoặc ResubmitAsync
    W->>W: Đọc workflow, xác định assignee
    W->>B: OnStepStartedAsync
    B->>DB: UNDER_REVIEW
    W->>DB: Instance/step + StepAssigned/outbox
    B->>DB: Lưu workflowInstanceId, COMMIT
    Note over KT,ND: Con người xử lý sau, transaction gửi đã kết thúc
    ND->>W: Approve đúng bước
    W->>W: Kiểm assignee/quyền/version
    alt Còn bước
        W->>B: OnStepStartedAsync
        W->>DB: Bước kế tiếp và thông báo
    else Duyệt cuối
        W->>B: OnApprovedAsync(RequiresESign=true)
        B->>DB: APPROVED + audit
        W->>DB: DocumentApproved trong outbox
    end
```

Callback Billing lỗi làm rollback transaction duyệt F03; không chấp nhận workflow approved nhưng Billing cập nhật thất bại.

### 8.4 Trả sửa, từ chối, gửi lại

```mermaid
sequenceDiagram
    actor ND as Người duyệt
    actor KT as Người gửi
    participant W as F03
    participant B as Billing
    participant V as F06
    participant DB as PostgreSQL
    ND->>W: Trả sửa hoặc từ chối + lý do
    W->>W: Kiểm assignee và chính sách onReject
    alt Kết quả trả sửa
        W->>B: OnRevisionRequestedAsync
        B->>DB: REVISION, bỏ đối soát, audit
        opt Bảng gốc
            B->>V: ReleaseHold
        end
        KT->>B: Sửa nguồn/tính lại nếu cần, đối soát lại
        KT->>B: Submit từ RECONCILED
        opt Bảng gốc
            B->>V: AcquireHold
        end
        B->>W: ResubmitAsync
        W->>DB: Cùng instance, tăng round
    else Từ chối kết thúc
        W->>B: OnRejectedAsync
        B->>DB: REJECTED + audit
        opt Bảng gốc
            B->>V: ReleaseHold
        end
        Note over KT,B: Không sửa/gửi lại trực tiếp bảng REJECTED
    end
```

### 8.5 Ký bất đồng bộ và phát hành

```mermaid
sequenceDiagram
    participant O as Outbox dispatcher
    participant E as F08 E-Sign
    participant B as Billing handler/renderer
    participant S as Simulator ký
    participant F as Kho tệp MinIO
    participant DB as PostgreSQL
    actor KT as Kế toán
    O->>E: DocumentApproved sau commit
    E->>B: LoadForSigningAsync, RenderAsync
    B-->>E: APPROVED, người ký, PDF
    E->>F: Lưu PDF gốc
    E->>DB: Session PENDING_SEND + hash + signer snapshot
    E->>B: OnSigningStartedAsync
    B->>DB: SIGNING + signingSessionId
    Note over E,S: Worker gửi sau, không giữ transaction chờ ký
    E->>S: Gửi envelope
    S-->>E: Tiếp nhận / đang ký
    S-->>E: Callback/webhook kết quả
    E->>E: Xác thực webhook, xử lý qua worker
    alt Ký thành công
        E->>S: Tải tệp ký
        E->>E: Kiểm hash
        E->>F: Lưu tệp đã ký
        E->>DB: Session SIGNED + timeline
        E->>B: OnSignedAsync(sessionId, fileId, hash)
        B->>E: Kiểm bằng chứng phiên hiện tại
        B->>DB: SIGNED + signedFileId + audit
        E->>DB: SigningCompleted/outbox
        KT->>B: Phát hành + expectedVersion
        B->>E: Kiểm SIGNED, phiên/tệp, SignedAt
        B->>DB: ISSUED, người/thời điểm, BillingIssued/outbox
    else Ký lỗi / hủy / hết hạn
        E->>DB: Lưu trạng thái lỗi và nguyên nhân
        E->>B: OnSigningFailedAsync
        B->>DB: APPROVED + audit
        Note over KT,E: Gửi phiên mới hoặc quản trị retry theo trạng thái F08
    end
```

F08 có webhook bền vững/retry/đối soát riêng; sơ đồ là giao tiếp chính, không thay thiết kế chi tiết F08. Kết quả có thể thu nhận qua cơ chế đối soát F08 nếu callback chậm. Gửi ký thủ công vẫn qua ISigningService, không phải đường ký riêng trong Billing.

### 8.6 Bảng điều chỉnh

```mermaid
sequenceDiagram
    actor KT as Kế toán
    participant B as Billing
    participant DB as PostgreSQL
    participant W as F03
    participant E as F08
    KT->>B: Tạo adjustment(effect, reason)
    B->>DB: Khóa gốc, kiểm ORIGINAL và trạng thái
    B->>DB: Tạo PSA, audit lý do
    B-->>KT: ADJUSTMENT/CALCULATED chưa có dòng
    KT->>B: Thêm originalLineId + quantity + expectedVersion
    B->>DB: Khóa gốc trước, adjustment sau
    B->>DB: Snapshot gốc, CREDIT đã giữ chỗ
    B->>B: Tính theo giá/thuế gốc, kiểm giới hạn
    alt Hợp lệ
        B->>DB: Lưu dòng/tổng/audit, không đổi gốc
        KT->>B: Đối soát và trình
        B->>W: Workflow PAYMENT_SHEET riêng
        W->>B: Duyệt cuối
        W-->>E: DocumentApproved qua outbox
        E->>B: Kết quả ký cho adjustment
        KT->>B: Phát hành adjustment đã SIGNED
    else Vượt giới hạn / sai dòng
        B->>DB: Rollback
        B-->>KT: Lỗi nghiệp vụ
    end
```

## 9. API và phân quyền

Prefix **/api/v1/payment-sheets**. JWT/quyền F01 kiểm trước nghiệp vụ. Duyệt/hủy ký/retry/tải tệp vẫn thuộc API F03/F08 tương ứng.

| Method / đường dẫn            | Quyền                  | Body / kết quả                            |
| ----------------------------- | ---------------------- | ----------------------------------------- |
| GET /                         | PaymentSheet.Read      | status?, page=0, size=20; PageResponse    |
| GET /{id}                     | PaymentSheet.Read      | SheetDetail: sheet và lines               |
| GET /create-options           | PaymentSheet.Create    | contractId?, periodId?; lựa chọn/preview  |
| POST /                        | PaymentSheet.Create    | CreateSheetRequest; 201 Created           |
| POST /{id}/request-correction | PaymentSheet.Create    | expectedVersion, reason                   |
| POST /{id}/recalculate        | PaymentSheet.Create    | expectedVersion, reason                   |
| POST /{id}/reconcile          | PaymentSheet.Reconcile | expectedVersion                           |
| POST /{id}/submit             | PaymentSheet.Submit    | expectedVersion                           |
| POST /{id}/send-esign         | PaymentSheet.SendESign | Không cần body nghiệp vụ                  |
| POST /{id}/issue              | PaymentSheet.Publish   | expectedVersion                           |
| POST /{id}/adjustments        | PaymentSheet.Adjust    | effect: CREDIT/DEBIT, reason              |
| POST /{id}/adjustment-lines   | PaymentSheet.Adjust    | originalLineId, quantity, expectedVersion |
| GET /{id}/pdf                 | PaymentSheet.Read      | application/pdf dựng từ Billing           |
| PATCH /{id}/lines/{lineId}    | PaymentSheet.Create    | Endpoint cũ, luôn chặn chỉnh tiền         |

Các POST ghi trên có `[Idempotent]`, cần Idempotency-Key. expectedVersion nằm trong JSON body, không nhầm với If-Match của API sửa record F06. BillingService giới hạn page tối thiểu 0, size 1–100.

### 9.1 Ví dụ JSON

Lập bảng (ID lấy từ môi trường đang dùng):

```json
{
  "contractId": "UUID_HOP_DONG",
  "periodId": "UUID_KY_F06",
  "periodFrom": "2026-12-01",
  "periodTo": "2026-12-31",
  "volumeLockSeq": 2,
  "lines": [
    {
      "serviceCode": "CONT40_HANDLING",
      "from": "2026-12-01",
      "to": "2026-12-31",
      "quantity": 10,
      "priceListId": "UUID_BANG_GIA"
    }
  ]
}
```

Đây là cấu trúc minh họa, không phải body đầy đủ nếu kỳ có thêm dịch vụ/đoạn giá. UUID_* là placeholder, không gửi nguyên văn.

Ghi nhận sai lệch/xác nhận tính lại:

```json
{
  "expectedVersion": 3,
  "reason": "Đối chiếu lại sản lượng theo biên bản đã được Khai thác xác nhận"
}
```

Tạo adjustment và thêm dòng là **hai request**:

```json
{ "effect": "CREDIT", "reason": "Giảm sản lượng đã tính thừa theo biên bản đối chiếu" }
```

```json
{ "originalLineId": "UUID_DONG_GOC", "quantity": 2, "expectedVersion": 0 }
```

### 9.2 Lỗi

| Mã                      | HTTP | Ý nghĩa                                                        |
| ----------------------- | ---- | -------------------------------------------------------------- |
| PAY_NOT_FOUND           | 404  | Không có bảng/dòng                                             |
| PAY_INVALID_INPUT       | 422  | Dòng/kỳ/quantity/lý do/điều chỉnh sai; kể cả API chỉnh tiền cũ |
| PAY_CONTRACT_NOT_ACTIVE | 422  | Hợp đồng không ACTIVE hoặc không bao phủ kỳ khi lập/tính lại   |
| PAY_PRICE_NOT_FOUND     | 422  | Thiếu giá hoặc tiền tệ giá không phù hợp                       |
| PAY_NEGATIVE_TOTAL      | 422  | Tính ra tiền âm                                                |
| PAY_INVALID_STATE       | 409  | Sai trạng thái, sai lệch chưa xử lý hoặc chưa đủ chứng từ ký   |
| PAY_VERSION_CONFLICT    | 409  | Version/lockSeq hoặc dữ liệu đã đổi                            |

F03/F05/F06/F08 có thể trả mã riêng, ví dụ VOL_PERIOD_NOT_LOCKED, SIG_SESSION_ACTIVE. Không diễn giải mọi lỗi là “chưa có sản lượng”.

## 10. Giao diện và PDF

### 10.1 Màn hình

| Màn                | Chức năng                                                                                   |
| ------------------ | ------------------------------------------------------------------------------------------- |
| /billing           | Danh sách/kỳ/trạng thái/tổng bọc trong `<Card size="small">`, căn phải cột tiền `.pf-money`; bấm số bảng mở chi tiết |
| /billing/new       | Chọn hợp đồng/kỳ, xem SL và đoạn giá, lưu bảng                                              |
| /billing/{id}      | `DocumentHeader` + bố cục 2 cột chuẩn (trái: chi tiết, dòng/tổng, sai lệch/tính lại, khóa nút đối soát khi đang có sai lệch, trình, phiên F08, phát hành/điều chỉnh; phải: `WorkflowProgressCard` dính theo cuộn), link lịch sử Audit |
| /customers/{id}    | Tổng quan và tab Bảng thanh toán theo khách hàng (đọc qua `IPaymentSheetQuery` với quyền `PaymentSheet.Read`) |
| Inbox / Review F03 | Bố cục 3 hàng đồng bộ: Bước 1 (`Kế toán trưởng`) **`Duyệt & Ký`** OTP tích xanh → Bước 2 (`Ban Giám đốc`) **`Duyệt & Ký`** OTP + mộc tròn đỏ; thẻ `SigningStatusSideCard` tự poll mỗi `2s` và tự invalidate `review-preview-billing` để tải ngay PDF đã ký khi `SIGNED` |
| Xử lý phiên ký F08 | Quản trị retry theo quyền (`ESign.Admin` cấp cho `ADMIN`, `CHIEF_ACCOUNTANT`, `ACCOUNTANT`); tự làm mới cache `["billing"]` sau gửi/hủy ký |

**Tổng hiện tại** là số đang lưu; **Tổng dự kiến** là preview, chỉ ghi khi xác nhận. Hai tổng bằng nhau khi nguồn không đổi. Ghi nhận sai lệch không tự gửi thông báo giao việc.

### 10.2 PDF & Phân cấp 2 tầng chữ ký

| Loại             | Nguồn/ý nghĩa                                        |
| ---------------- | ---------------------------------------------------- |
| PDF dự thảo      | Bảng chưa duyệt, có nhãn dự thảo, phục vụ đối chiếu  |
| PDF bảng tính    | Bản dựng từ Billing (`BillingModule.cs` + `PdfDocuments.cs`, 3 cột: **Đại diện Khách hàng \| Phòng Kế toán \| Ban Giám đốc**). Sau khi Kế toán trưởng duyệt bước 1 bằng OTP, cột **Phòng Kế toán** tự động in **khung chữ ký tích xanh nội bộ** (không mộc đỏ) |
| PDF gốc phiên ký | F08 lưu cố định khi bắt đầu phiên (đã có tích xanh Kế toán trưởng + tọa độ `SIG_POS` ở cột Ban Giám đốc) |
| PDF đã ký        | F08 tải từ provider/simulator sau khi đóng **khung chữ ký Ban Giám đốc + Mộc tròn đỏ công ty**, kiểm SHA-256 và lưu MinIO |

Renderer có khách hàng/hợp đồng/kỳ, bảng dịch vụ/đoạn ngày, SL thực/tính phí, giá, thuế, tổng và số trang (font Unicode đủ dấu tiếng Việt). PDF bảng tính **không thay** PDF đã ký. Tải/xem trực tiếp tệp ký qua `/api/v1/signing-sessions/{id}/files/signed/content` hoặc `SigningPanel`/`SigningStatusSideCard`.

Dev dùng simulator theo phương án đề cho phép, không phải chữ ký số pháp lý. Thay bố cục renderer không ghi đè tệp gốc/đã ký của phiên cũ.

## 11. Transaction, đồng thời và truy vết

| Tình huống                | Cơ chế                                                             |
| ------------------------- | ------------------------------------------------------------------ |
| Bấm lưu/submit nhiều lần  | Idempotency-Key/transaction; Shared phát lại kết quả cùng khóa     |
| Hai request tạo cùng kỳ   | Unique index, request thua rollback cả usage F05                   |
| Màn hình giữ version cũ   | expectedVersion + khóa hàng; trả 409                               |
| Giá đổi trong khi lập     | F05 khóa/capture nguồn và usage; backend tính lại trước ghi        |
| Kỳ mở lại sau lập         | lockSeq phải khớp; tính lại/đối soát lại                           |
| Kỳ mở trong khi duyệt     | Hold F06 chặn mở; nhả khi trả sửa/từ chối                          |
| CREDIT đồng thời          | Khóa gốc trước adjustment, tuần tự kiểm phần được giảm             |
| Duyệt trùng/nhảy bước     | F03 kiểm step/assignee/version/transaction                         |
| Callback cũ/lặp           | F08 xử lý trạng thái/event; Billing kiểm phiên/bằng chứng hiện tại |
| Notification/provider lỗi | Outbox/retry Shared/F08, xử lý sau commit nghiệp vụ                |

Hold bảng gốc hiện **không nhả khi APPROVED/SIGNED/ISSUED**; kỳ của chứng từ đã duyệt tiếp tục được bảo vệ. Không suy diễn phát hành xong tự mở kỳ.

### 11.1 Audit

Root/entity PAYMENT_SHEET, ID bảng. Action chính:

- CREATED, SOURCE_CORRECTION_REQUESTED, RECALCULATED.
- RECONCILED, SUBMITTED, UNDER_REVIEW, REVISION, REJECTED, APPROVED.
- SIGNING, SIGNED, SIGNING_FAILED, ISSUED.
- ADJUSTMENT_CREATED, ADJUSTMENT_LINE_ADDED.

Tính lại lưu before/after: dòng/tổng/lockSeq; after có PriceUsageId. Trạng thái yêu cầu sửa còn mở suy từ action mới nhất trong SOURCE_CORRECTION_REQUESTED/RECALCULATED; không có bảng ticket riêng.

### 11.2 Thông báo

F09 nhận StepAssigned, DocumentApproved, RevisionRequested, DocumentRejected từ F03. Listener Billing nhận SigningCompleted/SigningFailed/BillingIssued để thông báo **người tạo bảng**; lưu notification và phát event realtime qua cơ chế outbox/chống trùng.

Không khẳng định đã có thông báo riêng cho mỗi sai lệch, mọi vai trò hoặc mọi trạng thái ký trung gian.

## 12. Chạy và nghiệm thu

### 12.1 Môi trường local

DB thử riêng **portflow_billing_test**, PostgreSQL cổng 5433. DB cũ giữ nguyên do lịch sử migration không khớp TEST. Không xóa/repair DB cũ chỉ để làm theo tài liệu này. Lệnh sau giả định hạ tầng và migration DB thử đã chuẩn bị.

Tại portflow-api:

```powershell
$env:DB_URL='jdbc:postgresql://localhost:5433/portflow_billing_test'
dotnet run --project src/PortFlow.Host --launch-profile dev
```

Terminal khác tại BE:

```powershell
$env:Simulator__Database='Host=localhost;Port=5433;Database=portflow_billing_test;Username=portflow;Password=portflow'
dotnet run --project src/PortFlow.ESign.Simulator --launch-profile dev
```

Tại portflow-web:

```powershell
npm.cmd run dev
```

Local: API 8080, simulator 8090, Keycloak 8180, FE 5173. Bật ESign cho CONTRACT/PAYMENT_SHEET và job ký; API key/webhook secret cấu hình dev phải khớp simulator. Không chép secret sản xuất vào tài liệu.

Tài khoản realm dev: ops01 (SL), acc01 (Billing), chiefacc (Kế toán trưởng), director (Giám đốc). Quyền và assignee phụ thuộc DB/workflow cấu hình; không dùng tài khoản seed cho môi trường thật.

### 12.2 Ca nghiệm thu

| Ca                       | Kỳ vọng                                                      |
| ------------------------ | ------------------------------------------------------------ |
| Luồng chuẩn              | Lập → đối soát → hai bước duyệt seed → ký simulator → ISSUED |
| Kỳ chưa khóa/SL pending  | Chặn lập hoặc bị F06 chặn khóa                               |
| Dịch vụ/UOM sai          | Chặn; sửa đúng ở module phụ trách                            |
| Giá đổi giữa kỳ          | Tách dòng, phân SL theo ngày                                 |
| minQty/mandatory 0 SL    | Áp dụng từng đoạn; không tự bỏ mandatory                     |
| Ghi nhận sai lệch        | Bỏ đối soát, chặn đối soát trước tính lại                    |
| Sửa F06/tính lại         | Chờ khóa lại; cập nhật lockSeq/tổng; audit before/after      |
| PATCH tiền tùy ý         | Chặn dù có quyền tạo bảng                                    |
| Trả sửa                  | Nhả hold, đối soát/gửi lại, giữ instance/tăng round          |
| Sai người duyệt          | F03 từ chối; người gửi không tự duyệt                        |
| Ký lỗi/hủy               | Lý do rõ, bảng về APPROVED, ký lại đúng cơ chế               |
| Phát hành sớm            | Chặn khi chưa SIGNED/thiếu bằng chứng                        |
| CREDIT vượt              | Chặn cả cộng dồn nhiều adjustment                            |
| Request trùng/version cũ | Không tạo trùng, không ghi đè dữ liệu mới                    |

### 12.3 Bằng chứng kiểm tra

- Lần kiểm tra tích hợp gần nhất có Docker (21/11/2026): **23/23 test Billing tự động qua**. Integration dùng PostgreSQL/MinIO và F03/F08 thật; phản hồi provider được giả lập trong test.
- Lần kiểm tra cập nhật (30/11/2026) sau khi bổ sung `BillingCustomerQuery`, sửa quyền link Audit và đồng bộ test ký: **32/32 test BE** (`BillingMathTests` gồm 4 unit test mới cho `BillingCustomerQuery`, `BillingCalculationTests`, `CustomerOverviewTests`, `ArchitectureTests`) qua; FE `tsc --noEmit` và `eslint` sạch, `vitest` qua **18/18** (`PaymentSheetSigning.test.tsx` 3/3, `CustomerCompletion.test.tsx` 15/15).
- Lần kiểm tra cập nhật (14/12/2026) sau khi bổ sung `PendingCorrection` (đọc `occurred_at` kiểu `NodaTime.Instant`) trả về từ `DetailAsync`/các thao tác cập nhật, hiển thị banner cảnh báo sai lệch + thuế suất snapshot + kiểm tra quyền đọc cho link Hợp đồng/Khách hàng trên `PaymentSheetDetailPage`, mở link `/billing/{uuid}` trên `notificationLink.ts`, thêm migration `V2026_12_14_1100__grant_billing_audit_read.sql` cấp `Audit.Read` cho `ACCOUNTANT`/`CHIEF_ACCOUNTANT`, và cập nhật `CustomerIntegrationTests` + `BillingCalculationTests` (khớp tách `OPS01`/`OPSLEAD`): BE trên Docker **55/55 test qua** (gồm **32/32 integration test thật**: `BillingInputIntegrationTests` 14/14 kể cả luồng Ghi nhận sai lệch → tính lại và `CustomerIntegrationTests` 18/18, cùng **23/23 unit test** `BillingCalculationTests`/`BillingMathTests`/`CustomerOverviewTests`); FE `tsc --noEmit`, `eslint` sạch 0 lỗi, `vitest` **22/22 qua** (`PaymentSheetDetailPage.test.tsx` 3/3, `notificationLink.test.ts` 1/1, `PaymentSheetSigning.test.tsx` 3/3, `CustomerCompletion.test.tsx` 15/15) và `npm run build` qua.
- FE đã build/typecheck, lint file đổi; PDF Sao Mai render thành ảnh và kiểm bố cục.
- Người dùng đã test tay PS-202612-00001 tới phiên F08 hiển thị Đã ký và bảng ISSUED. Đây là bằng chứng luồng thuận local, không phải chứng minh mọi nhánh lỗi.
- Trả sửa, ký lỗi/thử lại, CREDIT, tính lại có test tự động; chưa ghi nhận test tay đầy đủ mọi ca.

Tại BE, Docker phải hoạt động:

```powershell
dotnet test tests/PortFlow.Tests/PortFlow.Tests.csproj --filter "FullyQualifiedName~PortFlow.Tests.Billing"
```

Tại FE:

```powershell
npm.cmd run build
npm.cmd exec eslint -- src/features/billing
```

Kết quả chỉ đúng cho code/cấu hình đã chạy; cần kiểm lại sau thay đổi ảnh hưởng nghiệp vụ.

## 13. Giới hạn hiện tại

1. **Điều chỉnh:** theo quantity dương và giá/thuế gốc; chưa có điều chỉnh giá/thuế hồi tố hoặc sửa/xóa dòng adjustment trên UI.
2. **Sai lệch:** lưu audit và hiển thị banner cảnh báo lý do/người ghi nhận ngay trên chi tiết bảng; chưa có ticket giao bộ phận/thông báo tự động và xác minh tài liệu đính kèm riêng.
3. **Hợp đồng:** còn SQL liên module; chưa chứng nhận mọi loại phụ lục/điều khoản theo thời gian. Kịch bản phức tạp cần nghiệm thu riêng.
4. **Giá:** snapshot khi lập/tính lại. Đối soát/submit kiểm dòng đã chụp và SL, không tự cập nhật giá mới; cần tính lại trước duyệt nếu áp dụng thay đổi giá.
5. **Quyền dữ liệu:** controller kiểm PaymentSheet.*, F03 kiểm assignee; chưa có scope phòng ban theo từng bảng tại controller Billing.
6. **Chứng từ:** simulator đồ án, không phải hóa đơn/chữ ký số pháp lý; chưa có nghiệp vụ thu tiền/sổ công nợ.
7. **Dữ liệu thử:** seed nằm trong bảng thật; adapter demo cũ đã được xóa sạch. Không gọi seed là dữ liệu kinh doanh thật.

Đây là mô tả đúng hiện trạng để bàn giao, không phải yêu cầu mở rộng code trong lần cập nhật tài liệu này.

## 14. Mã nguồn tham chiếu

Đường dẫn tính từ docs/specs:

| Nội dung                        | File                                                                                                     |
| ------------------------------- | -------------------------------------------------------------------------------------------------------- |
| Nghiệp vụ/tích hợp              | [BillingService.cs](../../backend/src/Billing/PortFlow.Billing/BillingService.cs)                   |
| SQL/khóa/version/CREDIT/counter | [BillingStore.cs](../../backend/src/Billing/PortFlow.Billing/BillingStore.cs)                       |
| DTO/lỗi/tính tiền/event         | [BillingModels.cs](../../backend/src/Billing/PortFlow.Billing/BillingModels.cs)                     |
| Handler/renderer/listener       | [BillingModule.cs](../../backend/src/Billing/PortFlow.Billing/BillingModule.cs)                     |
| Truy vấn theo khách hàng (F02)  | [BillingCustomerQuery.cs](../../backend/src/Billing/PortFlow.Billing/BillingCustomerQuery.cs)       |
| API/quyền                       | [PaymentSheetsController.cs](../../backend/src/Billing/PortFlow.Billing/PaymentSheetsController.cs) |
| Lựa chọn/preview                | [BillingCreateOptions.cs](../../backend/src/Billing/PortFlow.Billing/BillingCreateOptions.cs)       |
| Schema chính                    | [billing_init.sql](../../backend/db/migration/V2026_10_28_1000__billing_init.sql)                   |
| Workflow seed                   | [R__workflow_seed.sql](../../backend/db/migration/R__workflow_seed.sql)                             |
| Unit test tính tiền & query KH  | [BillingMathTests.cs](../../backend/tests/PortFlow.Tests/Billing/BillingMathTests.cs)               |
| Integration test                | [BillingCalculationTests.cs](../../backend/tests/PortFlow.Tests/Billing/BillingCalculationTests.cs) |
| FE lập bảng                     | [CreatePaymentSheetPage.tsx](../../frontend/src/features/billing/pages/CreatePaymentSheetPage.tsx)                   |
| FE chi tiết/hành động           | [PaymentSheetDetailPage.tsx](../../frontend/src/features/billing/pages/PaymentSheetDetailPage.tsx)                   |
| FE danh sách                    | [PaymentSheetListPage.tsx](../../frontend/src/features/billing/pages/PaymentSheetListPage.tsx)                       |
| FE API                          | [billing.ts](../../frontend/src/features/billing/api/billing.ts)                                                     |

Không chạy migration bằng cách copy ví dụ từ tài liệu; dùng migration và quy trình triển khai của repository.
