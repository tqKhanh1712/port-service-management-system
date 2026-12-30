# PortFlow API (.NET 10)

> **Cập nhật:** 24/12/2026

Backend **.NET 10** theo kiến trúc **Modular Monolith** (map từ thiết kế Spring Modulith gốc, tách rõ ranh giới `PortFlow.<Module>.Api` và `PortFlow.<Module>` được kiểm chứng bằng `ArchitectureTests`). Toàn bộ các phân hệ nghiệp vụ **F00 → F11** đã được triển khai và tích hợp End-to-End:

| Mã | Module (.NET) | Phạm vi đã triển khai |
|---|---|---|
| **F00** | `PortFlow.Shared` | Outbox/RabbitMQ, Idempotency, ShedLock (`JobLockProvider`), Attachment MinIO, `PdfDocuments` (PDFsharp/MigraDoc + font Unicode + mộc đỏ/tích xanh) |
| **F01** | `PortFlow.Identity` | Keycloak OIDC JWT, 9 vai trò lõi + 10 user mẫu, tách quyền SoD (`AUTH_SOD_VIOLATION`), phòng ban, ủy quyền duyệt thay, cấu hình `DocumentType.requiresESign` (§4.10) |
| **F02** | `PortFlow.Customer` | CRUD Khách hàng, chuẩn hóa & chống trùng MST, tạm ngưng/kích hoạt, lịch sử bất biến, tổng quan 360° liên kết F04/F05/F07 |
| **F03** | `PortFlow.Workflow` | Quy trình duyệt động nhiều cấp, điều kiện SpEL bỏ qua bước, Yêu cầu sửa (vòng duyệt), Từ chối, Inbox, SLA, OTP guard cho Kế toán trưởng ở bước 1 `PAYMENT_SHEET` |
| **F04** | `PortFlow.Contract` | Hợp đồng & Phụ lục, `CTR-01..07`, điều khoản hiệu lực theo ngày, phiên bản/diff, ghi chú theo điều khoản trên PDF (`ContractReviewNoteController`), ký điện tử cho cả HĐ & Phụ lục |
| **F05** | `PortFlow.Pricing` | Danh mục dịch vụ & ĐVT chuẩn, Bảng giá ưu tiên 4 tầng (`PRC-01..06`), chống trùng ngày GiST (`PRC-03`), khóa `used_in_billing` (`PRC-05`), bỏ qua bước Giám đốc với v1 |
| **F06** | `PortFlow.Volume` | Sản lượng 2 bước liên kết (`REQUEST` `#YC-xx` ↔ `ACTUAL`) + `Độc lập` (Import CSV), đối chiếu chênh lệch, `Khóa & Ký xác nhận` OTP tích xanh (`OPERATIONS_LEAD`), Mở lại kỳ xóa chữ ký cũ, Billing Hold |
| **F07** | `PortFlow.Billing` | Lập bảng thanh toán từ kỳ đã khóa (`PAY-01..07`), snapshot giá/thuế, Ghi nhận sai lệch & Tính lại, Đối soát, 2 cấp duyệt ký (Kế toán trưởng OTP tích xanh → Giám đốc mộc tròn đỏ), Phát hành & Bảng điều chỉnh CREDIT/DEBIT |
| **F08** | `PortFlow.ESign` + `PortFlow.ESign.Simulator` | Máy trạng thái phiên ký độc lập (`QĐ-01`) cho `CONTRACT`, `ADDENDUM`, `PAYMENT_SHEET`, SMS OTP (`/api/v1/signing-otp/*`, hộp thư `/sms-inbox`), webhook HMAC, hàng đợi xử lý phiên lỗi |
| **F09** | `PortFlow.Notification` | Consumer RabbitMQ cho Workflow/ESign/Contract/Pricing/Billing/SLA, đẩy realtime WebSocket/SignalR |
| **F10** | `PortFlow.Audit` | Audit 2 lớp (`BUSINESS`/`TECHNICAL`), phân cấp đọc theo vai trò & phòng ban, append-only & kiểm tra toàn vẹn chuỗi băm SHA-256 |
| **F11** | `PortFlow.Shared` + module jobs | Job định kỳ dùng chung `shared.shedlock` (hiệu lực/hết hạn/nhắc hạn HĐ & Bảng giá, quét SLA quá hạn, đồng bộ Keycloak, worker E-Sign) |

`db/migration/` chứa toàn bộ migration Flyway (bao gồm các migration mới nhất tháng 12/2026 cho sản lượng 2 bước, phân quyền Audit, SMS OTP và ký xác nhận khóa kỳ).

## Chạy cục bộ (End-to-End)

```powershell
# 1. Hạ tầng Docker (PostgreSQL :5433, Keycloak :8180, RabbitMQ :5672/15672, MinIO :9000/9001 + Flyway migrate)
docker compose --profile auth up -d

# 2. Chạy PortFlow API Host (API + Worker + SignalR tại cổng :8080)
dotnet run --project src/PortFlow.Host --launch-profile dev

# 3. Chạy E-Sign Simulator (cổng :8090, độ trễ ký mô phỏng 10 giây)
dotnet run --project src/PortFlow.ESign.Simulator --launch-profile dev

# Kiểm thử
dotnet test --filter "Category!=Integration"                  # unit + kiến trúc
dotnet test --filter "Category=Integration&Category!=Keycloak" # cần Docker (Testcontainers + Flyway, JWT ký giả)
dotnet test --filter "Category=Keycloak"                      # Keycloak thật
```

Compose dùng cùng image/cổng với compose bản Java nên không chạy song song hai bộ. Lấy token dev:
xem `infra/keycloak/README.md` (user mẫu `sales01`…`admin`, gồm `ops01` và `opslead`, mật khẩu `Portflow@123`).

## Profile

`ASPNETCORE_ENVIRONMENT` thay cho `SPRING_PROFILES_ACTIVE`, mặc định `api`. Biến môi trường cũ (`DB_URL` dạng JDBC,
`RABBITMQ_HOST`, `MINIO_ENDPOINT`, `SERVER_PORT`, `MANAGEMENT_PORT`, `KC_ISSUER`, `KC_JWKS`, `KC_SERVER_URL`,
`KC_SYNC_CLIENT_SECRET`, ...) vẫn được đọc.

| Profile | Web API | Listener RabbitMQ | Job | Cổng |
|---|---|---|---|---|
| `api` | ✓ | – | – | 8080 |
| `worker` | chỉ `/actuator` | ✓ | ✓ | 8081 |
| `dev` | ✓ | ✓ | ✓ | 8080 |

## Map Java → .NET (shared kernel)

| Spring (`com.portflow.shared`) | .NET (`PortFlow.Shared`) |
|---|---|
| `@Modulithic` + `allowedDependencies` | Project `PortFlow.<Module>.Api` (public) + `PortFlow.<Module>` (nội bộ); ProjectReference chỉ tới `.Api`; `ArchitectureTests.ModulesRespectBoundaries` |
| `AggregateRoot` (`@Version Long`) | `AggregateRoot<TId>`; EF interceptor gán `Version` 0 khi thêm, +1 khi sửa (concurrency token) |
| `Money`/`Quantity` (`BigDecimal`, HALF_UP) | `decimal`, `MidpointRounding.AwayFromZero`, giữ scale 2/3 |
| `DateRange`, `LocalDate`, `Instant`, `ZoneId` | NodaTime `LocalDate`, `Instant`, `DateTimeZone` |
| `ErrorCode` enum / `SysErrorCode` | `IErrorCode`, `ErrorCode` record, `SysErrorCode.SYS_*` |
| `@Transactional` / `TransactionTemplate` | `ITransactionRunner` trên `DbSession` (một kết nối + transaction cho mỗi scope, dùng chung cho EF Core và Dapper) |
| JPA repository / `JdbcClient` | EF Core (`AddPortFlowDbContext<T>`, snake_case) / Dapper |
| Flyway khi khởi động | Flyway CLI (container `flyway/flyway:11`) cùng thư mục `db/`; không dùng EF migration |
| `GlobalExceptionHandler` (ProblemDetail) | `IExceptionHandler` + `UseStatusCodePages` → `application/problem+json` có `errorCode`, `correlationId`, `errors` |
| Bean Validation | FluentValidation (`AbstractValidator<T>`), lỗi 422 `SYS_VALIDATION` |
| `CorrelationIdFilter` + MDC | `CorrelationIdMiddleware` + `AsyncLocal` + log scope |
| `@Idempotent` + aspect | `[Idempotent]` + action filter (cùng transaction, phát lại response, `Idempotent-Replayed`) |
| Spring Modulith Event Publication Registry | `DomainEventPublisher` ghi `shared.event_publication` cùng transaction; dispatcher sau commit; `IDomainEventListener<T>` (= `@ApplicationModuleListener`) |
| `@Externalized` + `ConfirmingRabbitMessagingTemplate` | `[Externalized]` + `RabbitEventExternalizer` (publisher confirm, timeout 10s) |
| `@RabbitListener` + `@IdempotentConsumer` | `AddRabbitListener<TEvent, THandler>(queue, idempotentConsumer)` + `IInboxGuard` |
| `RabbitTopology.consumerQueue(...)` | `services.AddConsumerQueue(queue, patterns)` (kèm `<queue>.dlq`) |
| `@Scheduled` + ShedLock | `IScheduledJob` + `JobLockProvider` (cùng bảng/giao thức `shared.shedlock`) |
| `AttachmentService` (MinIO) | `IAttachmentService`, `IAttachmentAccessPolicy`, Minio SDK |
| Actuator + Micrometer | `/actuator/health` (db, rabbit, minio), `/actuator/prometheus` (prometheus-net) |

## Map Java → .NET (identity, F01)

| Spring (`com.portflow.identity`) | .NET (`PortFlow.Identity`) |
|---|---|
| `oauth2ResourceServer().jwt()` + `NimbusJwtDecoder` (JWKS, iss, aud, skew 30s) | JwtBearer + `ConfigurationManager` đọc JWKS (`JwtAuthentication`) |
| `PortflowJwtAuthenticationConverter` → `TokenCurrentUser` | `JwtBearerEvents.OnTokenValidated` → `CurrentUserResolver` (JIT + cache 60s) |
| `RestAuthenticationEntryPoint` / `RestAccessDeniedHandler` | `OnChallenge` / `ProblemAuthorizationResultHandler` (401/403 ProblemDetail, `AUTH_SOD_VIOLATION`) |
| `@PreAuthorize("hasAuthority('X')")` | `[RequirePermission(Permission.X)]` (policy `perm:X`) |
| `hasPermission(#id, 'CONTRACT', 'read')` + `ScopeResolver` | `[RequireScope("CONTRACT")]` + `IScopeResolver` (filter sau permission) |
| `anyRequest().authenticated()`, public health/webhooks | Fallback policy = đã đăng nhập; `[AllowAnonymous]` cho health |
| `SecurityContextCurrentUserProvider` | `HttpContextCurrentUserProvider` (ngoài HTTP = `SystemUser`) |
| `Permission` enum | `Permission` hằng chuỗi (`Permission.CONTRACT_READ`) |
| JpaRepository (`AppUser`, `Role`, `Department`, `DocumentType`, `Delegation`) | `IdentityDbContext` (EF Core) |
| `UserDirectoryJdbc`, `IdentityQueries` (`JdbcClient`) | `UserDirectory`, `IdentityQueries` (Dapper) |
| Caffeine (`RolePermissionCache`, `CurrentUserCache`) | `MemoryCache` |
| `KeycloakAdminClient` (`RestClient`) + `KeycloakUserSyncJob` (ShedLock) | `KeycloakAdminClient` (`HttpClient`) + `IScheduledJob` |
| `@WithPortflowUser` / `TestJwtIssuer` (Nimbus) | `TestJwtIssuer` (ký RS256 + JWKS handler giả) / `KeycloakFixture` (Keycloak thật) |

## Map Java → .NET (workflow, F03)

| Spring (`com.portflow.workflow`) | .NET (`PortFlow.Workflow`) |
|---|---|
| `ApprovableDocumentHandler` (bean của module hồ sơ) | `IApprovableDocumentHandler` (đăng ký DI; `HandlerRegistry` tra theo loại hồ sơ) |
| `WorkflowService` / `WorkflowEngine` (`@Transactional`) | `IWorkflowService` / `WorkflowEngine` (`ITransactionRunner`) |
| JPA `WorkflowDefinition`, `WorkflowInstance` (+ `StepInstance`, `ApprovalAction`) | `WorkflowDbContext` (EF Core, `jsonb`, version `long`) |
| `SpelConditionEvaluator` (`SimpleEvaluationContext`) | `SpelConditionEvaluator` – parser riêng cho tập con SpEL (so sánh, `and/or/not`, số học, `matches`, `?:`), biến whitelist |
| `@stepAuth.canAct(#stepId)` trong `@PreAuthorize` | `[TypeFilter(StepActorFilter)]` → `IStepAuthorization` (403 + audit `ActionDenied` ở transaction riêng) |
| `InboxQueryService` (`JdbcClient`) | `InboxQueryService` (Dapper) |
| `SlaScanner` (`@Scheduled` + ShedLock) | `SlaScanner` (`IScheduledJob`, cron `0 */5 * * * *`) |
| `@ApplicationModuleListener UserDeactivated` | `IDomainEventListener<UserDeactivated>` |
| `TestApprovableDocuments` / `RecordingDocumentHandler` | `Workflow/Testing/TestApprovableDocuments.cs` (`TEST_DOC`, `TEST_DOC_ALL`) |

## Khác biệt cần biết

- `Money` kiểm tra mã tiền tệ theo định dạng `^[A-Z]{3}$` (Java dùng `Currency.getInstance`).
- `DateRange.Intersect` trả `null` thay cho `Optional.empty()`.
- `event_publication.event_type`/`listener_id` lưu tên kiểu .NET, nên bản Java và bản .NET không resubmit được event của nhau.
- Message RabbitMQ có thêm `message_id`, `correlation_id`, header `eventType`, `x-occurred-at` (Java chưa gắn được).
- API module là async (`Task<...>`) và trả `null` thay cho `Optional`.
- `GET /api/v1/users/lookup` thiếu `role` → 400 `SYS_BAD_REQUEST` như Java; lỗi model binding khác → 422.
- Endpoint F00 đã có phân quyền như Java: outbox cần `System.Admin`, đính kèm cần đăng nhập, `/actuator/prometheus` cần đăng nhập.
- Tất cả 4 loại hồ sơ nghiệp vụ (`CONTRACT`, `ADDENDUM`, `PRICE_LIST`, `PAYMENT_SHEET`) đã đăng ký đầy đủ `IApprovableDocumentHandler` và dùng workflow thật.
- Ba loại hồ sơ pháp nhân (`CONTRACT`, `ADDENDUM`, `PAYMENT_SHEET`) đã tích hợp đầy đủ `ISignableDocumentHandler` + `IDocumentRenderer` với `PortFlow.ESign` và `PortFlow.ESign.Simulator`.
- **Chỉ dev:** `Portflow:Workflow:Demo:Enabled` (tắt mặc định trên môi trường chuẩn) hỗ trợ endpoint demo workflow; `Portflow:ESign:Provider=simulator` mở `GET /api/v1/signing-otp/simulator-inbox` phục vụ hộp thư OTP `/sms-inbox`.

## Tài liệu & Kiểm thử theo phân hệ

- **Bộ tài liệu đặc tả đầy đủ 11 phân hệ (F01 → F11, bao gồm E-Sign & SMS OTP):** được duy trì thống nhất tại một nguồn duy nhất tại [`docs/specs/`](../docs/specs/).

Kiểm thử theo phân hệ:

```powershell
dotnet test --filter 'FullyQualifiedName~PortFlow.Tests.Contract'
dotnet test --filter 'FullyQualifiedName~PortFlow.Tests.Billing'
dotnet test --filter 'FullyQualifiedName~PortFlow.Tests.Volume'
dotnet test --filter 'FullyQualifiedName~PortFlow.Tests.ESign'
```

Nếu Testcontainers không tự nhận Docker Desktop trên macOS, đặt `DOCKER_HOST` tới socket Docker đang dùng
(ví dụ `unix://$HOME/.docker/run/docker.sock`).
