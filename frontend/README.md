# PortFlow Web

Giao diện web (SPA) của hệ thống **PortFlow** — quản lý trọn vẹn luồng nghiệp vụ dịch vụ cảng End-to-End: khách hàng, hợp đồng & phụ lục, danh mục dịch vụ/bảng giá ưu tiên 4 tầng, ghi nhận & đối soát sản lượng 2 bước, bảng thanh toán & điều chỉnh công nợ, quy trình phê duyệt động (workflow), ký điện tử kèm SMS OTP, thông báo realtime và nhật ký kiểm toán SHA-256. Frontend chỉ là lớp trình bày: toàn bộ nghiệp vụ, workflow và phân quyền nằm ở backend ([`backend/`](../backend/), .NET 10); đăng nhập dùng Keycloak (OIDC).

## Mục lục

- [Công nghệ](#công-nghệ)
- [Chạy nhanh](#chạy-nhanh)
- [Biến môi trường](#biến-môi-trường)
- [Các lệnh npm](#các-lệnh-npm)
- [Kiến trúc](#kiến-trúc)
- [Quy ước khi phát triển](#quy-ước-khi-phát-triển)
- [Tài liệu thiết kế](#tài-liệu-thiết-kế)

---

## Công nghệ

| Nhóm           | Thư viện / công cụ                                                 |
| -------------- | ------------------------------------------------------------------ |
| UI             | React 19, Ant Design 6 (locale `vi_VN`), `@ant-design/icons`       |
| Build / dev    | Vite 8, TypeScript 6 (`strict` qua `tsconfig.app.json`)            |
| Routing        | React Router 7 (`createBrowserRouter`, lazy-load theo feature)     |
| Dữ liệu server | TanStack React Query 5, Axios                                      |
| Form & kiểm tra | React Hook Form + Zod 4 (`@hookform/resolvers`)                   |
| Xác thực       | `oidc-client-ts` + `react-oidc-context` (Authorization Code + PKCE) |
| Ngày tháng     | Day.js (locale `vi`)                                               |
| Test           | Vitest 4, Testing Library, jsdom                                   |
| Chất lượng code | ESLint 10 (flat config), Prettier 3                               |

---

## Chạy nhanh

### Yêu cầu

- **Node.js** đủ mới cho Vite 8 (khuyến nghị Node 20.19+ hoặc 22.12+). Kiểm tra: `node -v`.
- **npm** (repo có `package-lock.json`, nên dùng `npm`).
- Backend `portflow` đang chạy (mặc định ở `http://localhost:8080`) và Keycloak realm `portflow` (mặc định ở `http://localhost:8180`), nếu muốn đăng nhập thật.

### Các bước

```bash
# 1. Cài dependency
npm install

# 2. Tạo file cấu hình môi trường cục bộ
cp .env.example .env.local      # chỉnh giá trị nếu môi trường khác mặc định

# 3. Chạy dev server
npm run dev
```

Mở trình duyệt tại **http://localhost:5173**.

Dev server (Vite) tự proxy mọi request `/api/*` sang `API_PROXY_TARGET` (mặc định `http://localhost:8080`), nên trình duyệt gọi cùng origin và không gặp lỗi CORS.

### Thử luồng nghiệp vụ End-to-End với backend .NET 10

Khi chạy đủ backend (`:8080`), `PortFlow.ESign.Simulator` (`:8090`), Keycloak (`:8180`) và frontend (`:5173`), bạn có thể mở song song 2 tab:
- **Tab 1:** `http://localhost:5173` — ứng dụng chính (10 tài khoản mẫu `sales01`, `salesmgr`, `legal01`, `ops01`, `opslead`, `acc01`, `chiefacc`, `director`, `director2`, `admin`, mật khẩu `Portflow@123`).
- **Tab 2:** `http://localhost:5173/sms-inbox` — hộp thư SMS OTP giả lập công khai để nhận mã OTP 6 số khi ký hợp đồng, phụ lục, khóa kỳ sản lượng hoặc bảng thanh toán.

### Chạy bản production

```bash
npm run build      # tsc -b (kiểm tra kiểu) + vite build -> thư mục dist/
npm run preview    # phục vụ dist/ để thử bản build (mặc định http://localhost:4173)
```

Thư mục `dist/` là static site thuần, có thể đặt sau Nginx/CDN. Khi triển khai thật, cần:

- Cấu hình **fallback về `index.html`** cho mọi route (SPA), ví dụ Nginx `try_files $uri /index.html;`.
- Reverse proxy `/api` về backend (hoặc đặt `VITE_API_BASE_URL` thành URL đầy đủ và bật CORS ở backend).
- Đặt `VITE_OIDC_AUTHORITY` và `VITE_OIDC_CLIENT_ID` đúng với Keycloak của môi trường đó. Các giá trị này được **nhúng lúc build**, nên đổi môi trường phải build lại.
- Đăng ký redirect URI `https://<host>/auth/callback`, silent redirect `https://<host>/auth/silent` và post-logout `https://<host>/login` trong client Keycloak.

---

## Biến môi trường

Các biến nằm trong `.env.example`. Copy sang `.env.local` để ghi đè (file `*.local` đã nằm trong `.gitignore`).

| Biến                  | Mặc định                                 | Ý nghĩa                                                                                                  |
| --------------------- | ---------------------------------------- | -------------------------------------------------------------------------------------------------------- |
| `API_PROXY_TARGET`    | `http://localhost:8080`                  | Địa chỉ backend mà Vite dev server proxy `/api` tới. Chỉ dùng lúc dev, không lộ ra trình duyệt.           |
| `VITE_API_BASE_URL`   | `/api`                                   | Base URL cho mọi API call. Giữ `/api` nếu đi qua proxy/reverse proxy cùng origin.                        |
| `VITE_OIDC_AUTHORITY` | `http://localhost:8180/realms/portflow`  | OIDC issuer của Keycloak realm.                                                                          |
| `VITE_OIDC_CLIENT_ID` | `portflow-web`                           | Public SPA client (Authorization Code + PKCE, không có client secret).                                    |

Biến có tiền tố `VITE_` được đưa vào bundle phía client, **không** đặt bí mật (secret) vào đó.

---

## Các lệnh npm

| Lệnh                 | Tác dụng                                                         |
| -------------------- | ---------------------------------------------------------------- |
| `npm run dev`        | Chạy dev server tại cổng 5173 (strict port), có HMR.             |
| `npm run build`      | Kiểm tra kiểu rồi build production vào `dist/`.                  |
| `npm run preview`    | Xem thử bản build.                                               |
| `npm run typecheck`  | Chỉ kiểm tra kiểu TypeScript (`tsc -b`).                         |
| `npm run lint`       | ESLint toàn project.                                             |
| `npm test`           | Chạy Vitest (chế độ watch khi dev; dùng `npx vitest run` để chạy một lần). |
| `npm run format`     | Format bằng Prettier.                                            |
| `npm run format:check` | Kiểm tra format (dùng trong CI).                               |

---

## Kiến trúc

### 1. Tổng quan

```
┌────────────────────────── Browser ──────────────────────────┐
│  React SPA (portflow-web)                                    │
│  ├─ Router (React Router)      → chọn màn hình theo URL      │
│  ├─ Guards                     → RequireAuth / RequirePermission │
│  ├─ Feature modules            → nghiệp vụ theo domain       │
│  ├─ TanStack Query             → cache & đồng bộ dữ liệu     │
│  └─ Axios `http`               → gắn Bearer token, retry 401 │
└──────┬───────────────────────────────────────────┬───────────┘
       │ /api/* (REST, JSON)                        │ OIDC (redirect / silent)
       ▼                                            ▼
┌──────────────────┐                      ┌──────────────────┐
│ Backend portflow │                      │ Keycloak (realm  │
│ (../backend)     │◄── JWT access token ─│ portflow)        │
│                  │                      └──────────────────┘
└──────────────────┘
```

Frontend **không có server riêng**: chỉ là static bundle. Mọi dữ liệu đi qua REST API của backend, và mọi quyết định phân quyền cuối cùng do backend đưa ra (UI chỉ ẩn/hiện theo quyền để trải nghiệm tốt hơn).

### 2. Cấu trúc thư mục

```
frontend/
├── index.html                 # Entry HTML, mount #root
├── vite.config.ts             # Alias @ → src, proxy /api, cấu hình Vitest
├── src/
│   ├── main.tsx               # Điểm vào: render <App/>; xử lý callback silent OIDC
│   ├── app/                   # "Vỏ" ứng dụng: providers, router, layout, theme
│   │   ├── App.tsx            # Ghép AppProviders + RouterProvider
│   │   ├── providers.tsx      # AuthProvider, ConfigProvider (antd), QueryClientProvider
│   │   ├── router.tsx         # Khai báo toàn bộ route + guard + lazy-load
│   │   ├── theme.ts           # Theme Ant Design
│   │   └── layout/            # RootLayout, AppLayout (sidebar/header), navigation, chuông thông báo
│   ├── features/              # Một thư mục = một domain nghiệp vụ (xem bảng dưới)
│   │   └── <feature>/
│   │       ├── index.ts       # Barrel: export các page/hàm công khai của feature
│   │       ├── pages/         # Component màn hình (được route tham chiếu)
│   │       ├── components/    # UI con dùng trong feature
│   │       ├── api/           # Hàm gọi REST (dùng `http`)
│   │       ├── hooks/         # Hook React Query (useX, queryKeys)
│   │       ├── lib/           # Logic thuần: validate, format, tính toán (có unit test)
│   │       └── __tests__/ / *.test.tsx   # Test cạnh code hoặc trong thư mục test
│   ├── shared/                # Mã dùng chung, không phụ thuộc feature
│   │   ├── components/        # feedback, layout, page, data, status, document, brand
│   │   ├── hooks/             # useListQuery, useIdempotentMutation, useUnsavedChangesGuard, ...
│   │   ├── lib/               # http (axios), queryClient, problem (xử lý lỗi), format, statusLabels
│   │   ├── styles/global.css
│   │   └── types/api.ts       # Kiểu chung cho response phân trang, ...
│   ├── pages/NotFoundPage.tsx # Trang 404
│   └── test/                  # setup Vitest, render helper, fixtures dùng chung
├── public/                    # Tài nguyên tĩnh (favicon, icons.svg)
└── dist/                      # Output build (không commit)
```

### 3. Các feature (domain)

| Feature        | Đường dẫn chính                         | Vai trò                                                              |
| -------------- | --------------------------------------- | -------------------------------------------------------------------- |
| `auth`         | `/login`, `/auth/callback`, `/account`  | Đăng nhập OIDC, session, guard, trang tài khoản, từ chối truy cập.   |
| `inbox`        | `/` (trang chủ)                         | Hộp việc cần duyệt (3 tab), thống kê, SLA.                           |
| `review`       | `/review/:documentType/:documentId`     | Màn hình duyệt hồ sơ, tiến độ và lịch sử duyệt.                      |
| `customers`    | `/customers`, `/customers/:id`          | Danh sách/chi tiết/tạo-sửa khách hàng, tạm ngưng.                    |
| `contracts`    | `/contracts/...`, `/addenda/:id`        | Hợp đồng, phiên bản, điều khoản theo thời điểm, phụ lục.             |
| `catalog`      | `/catalog`                              | Danh mục dịch vụ và nhóm dịch vụ.                                    |
| `pricing`      | `/pricing/...`                          | Bảng giá, version, so sánh, xem trước đơn giá (resolve).             |
| `volume`       | `/volume`, `/volume/periods/:periodId`  | Tạo, nhập record, khóa/mở lại và xem audit kỳ sản lượng.              |
| `billing`      | `/billing/...`                          | Bảng thanh toán, ghi nhận sai lệch & tính lại, đối soát, phát hành, bảng điều chỉnh CREDIT/DEBIT. |
| `esign`        | `/esign`, `/admin/signing-sessions`, `/sms-inbox` | Quản lý phiên ký điện tử, hàng đợi xử lý phiên lỗi, modal ký SMS OTP, hộp thư OTP giả lập & thẻ tiến độ ký trực tiếp. |
| `notifications`| (chuông thông báo + realtime WebSocket) | Thông báo tức thời theo nghiệp vụ, deep-link tới hồ sơ, tự đánh dấu đã đọc khi mở xem hoặc xử lý hồ sơ. |
| `audit`        | `/audit`, `/audit/:documentType/:documentId` | Nhật ký kiểm toán phân cấp theo phòng ban/vai trò, chi tiết before/after và kiểm tra toàn vẹn chuỗi băm SHA-256. |
| `delegation`   | `/delegations`                          | Ủy quyền duyệt tạm thời (có hỗ trợ lọc loại hồ sơ & ghi vết thay mặt). |
| `workflow`     | (component dùng chung)                  | Tiến độ workflow, timeline, modal thao tác duyệt/ký OTP, hook dùng lại. |
| `admin`        | `/admin/...`                            | Quản trị: người dùng (đồng bộ Keycloak), phòng ban, vai trò & quyền (SoD), loại hồ sơ (bật/tắt ký số §4.10), định nghĩa workflow, job định kỳ (`/admin/scheduler`), hàng đợi outbox (`System.Admin`). |

Tài liệu chi tiết từng phân hệ nằm trong thư mục [`docs/specs/`](../docs/specs/) (xem mục [Tài liệu thiết kế](#tài-liệu-thiết-kế) bên dưới).

### 4. Routing và phân quyền

Toàn bộ route khai báo trong `src/app/router.tsx`, có dạng cây:

```
RootLayout                       ← layout gốc
├── /login, /auth/callback       ← công khai
└── RequireAuth                  ← chưa đăng nhập → chuyển sang /login
    └── AppLayout  (path "/")    ← khung sidebar + header
        ├── index                ← Inbox
        ├── customers/...        ← guarded(["Customer.Read"])
        ├── admin/...            ← guarded(["User.Admin"], ["Role.Admin"], ...)
        └── *  → /404
```

- **`RequireAuth`**: kiểm tra session OIDC. Chưa có session thì thử `signinSilent`, nếu không được thì chuyển tới `/login`.
- **`RequirePermission`** (`guarded([...])`): nhận danh sách quyền, đủ một quyền (`anyOf`) thì hiển thị, không thì hiển thị `ForbiddenPage`.
- **`<Can>`** và **`usePermission()`**: ẩn/hiện nút hoặc menu theo quyền.
- Quyền lấy từ `GET /api/me` (`permissions[]`), đưa vào `SessionContext`. Tên quyền có dạng `Domain.Action`, ví dụ `Contract.Create`, `Workflow.Admin`.

### 5. Code splitting

Mỗi feature được import động:

```ts
const contracts = () => import("@/features/contracts");
...
lazyPage(contracts, "ContractListPage")   // React.lazy + Suspense
```

Nhờ vậy bundle ban đầu chỉ gồm shell, auth và inbox; các feature khác được tải khi người dùng mở đúng màn hình. Vite tự tách chunk theo feature (xem `dist/assets/`).

### 6. Xác thực (OIDC)

- Thư viện: `oidc-client-ts` và `react-oidc-context`, flow **Authorization Code + PKCE**, client Keycloak là public client (không có secret).
- `src/features/auth/oidc.ts` tạo `userManager`. Token **chỉ giữ trong bộ nhớ** (`InMemoryWebStorage`), không lưu localStorage, để giảm rủi ro XSS đánh cắp token.
- Route callback: `/auth/callback` (đăng nhập). `/auth/silent` dùng cho silent renew qua iframe; `main.tsx` xử lý trường hợp này trước khi mount React.
- `automaticSilentRenew` làm mới token ngầm. Nếu renew lỗi, `emitSessionExpired` hiện `SessionExpiredModal`.
- Sau khi đăng nhập, `GET /api/me` lấy thông tin người dùng, phòng ban, vai trò, `dataScope` và danh sách quyền. Tài khoản bị khóa hoặc chưa gán phòng ban (lỗi `AUTH_USER_INACTIVE` / `AUTH_USER_NOT_PROVISIONED`) sẽ được `SessionProvider` hiển thị `AccountBlockedPage`.
- Có `actingFor` để hiển thị khi người dùng đang duyệt thay người khác (ủy quyền).

### 7. Gọi API và quản lý dữ liệu

**Lớp HTTP** (`src/shared/lib/http.ts`):

- Một instance Axios `http` dùng chung, `baseURL` = `VITE_API_BASE_URL`, timeout 10 giây.
- Request interceptor: gắn `Authorization: Bearer <token>`. Có thể bỏ qua bằng `skipAuth: true` (ví dụ `/health`).
- Response interceptor:
  - `401` → thử renew token rồi gửi lại đúng một lần; nếu vẫn lỗi thì báo session hết hạn.
  - `403` với mã `AUTH_USER_INACTIVE` / `AUTH_USER_NOT_PROVISIONED` → báo tài khoản bị chặn.

**Chuẩn lỗi** (`src/shared/lib/problem.ts`): backend trả lỗi dạng RFC 7807 (`ProblemDetail`) kèm `errorCode`, `correlationId` và `errors[]` theo từng field. Frontend map `errorCode` sang thông điệp hiển thị và dùng `ProblemAlert` để báo lỗi. Xung đột khi lưu được xử lý bằng `useConflictModal`.

**Server state** (TanStack Query, `src/shared/lib/queryClient.ts`):

- `staleTime` 30 giây, `retry` 1 lần.
- Mỗi feature có `queryKeys` riêng (ví dụ `contracts/hooks/queryKeys.ts`) để invalidate chính xác.
- Ghi dữ liệu dùng `useIdempotentMutation` (gửi kèm khóa idempotent để tránh tạo trùng khi bấm nhiều lần).
- Danh sách có phân trang/bộ lọc dùng `useListQuery`.
- Form cảnh báo khi rời trang có thay đổi chưa lưu nhờ `useUnsavedChangesGuard`.

**Kiểu dữ liệu**: các DTO nằm trong `api/*.ts` của từng feature. Các kiểu dùng chung như phân trang nằm ở `shared/types/api.ts`.

### 8. Giao diện

- Dùng **Ant Design** làm bộ component chính. `src/app/theme.ts` định nghĩa theme; `ConfigProvider` bật locale `vi_VN`.
- `shared/components/` gom các thành phần nghiệp vụ lặp lại:
  - `page/`: `PageHeader`, `FilterBar`, `PageSpinner`, `PlaceholderPage`
  - `feedback/`: `ProblemAlert`, `EmptyState`, `ReasonModal`, `useConflictModal`
  - `status/`: `StatusTag` (màu theo trạng thái, nhãn lấy từ `statusLabels.ts`)
  - `data/`: `MoneyText`, `DateText`
  - `document/`: `DocumentLayout`, `DocumentHeader`, `DocumentLink`
- Layout responsive: có nhánh riêng cho màn hình nhỏ (ví dụ `MobileActionBar` ở màn duyệt, `InboxCardList` thay cho bảng).

### 9. Luồng dữ liệu điển hình

Ví dụ mở danh sách hợp đồng:

```
ContractListPage
  └─ useContracts(filter)          (hooks/useContracts.ts, queryKey từ queryKeys.ts)
       └─ api/contracts.ts         → http.get("/contracts", { params })
            └─ interceptor gắn Bearer token
                 └─ backend /api/contracts
       ← JSON → React Query cache → render bảng
```

Ví dụ duyệt hồ sơ: `ReviewPage` lấy trạng thái từ `workflow` hooks, người dùng bấm Duyệt → mở `ApprovalActionModal` → gọi API → invalidate query của hồ sơ và inbox.

### 10. Kiểm thử

- Test đơn vị và logic thuần nằm trong `lib/` (ví dụ `sla.test.ts`, `contractLogic.test.ts`, `domain.test.ts`).
- Test màn hình dùng `@testing-library/react`, render qua `src/test/render.tsx` (đã bọc sẵn providers). Mock dữ liệu lấy từ `src/test/fixtures.ts` hoặc `fixtures.ts` của feature.
- `src/test/setup.ts` nạp `jest-dom` và cấu hình môi trường jsdom.

```bash
npx vitest run                 # chạy một lần
npx vitest run src/features/contracts   # chỉ một feature
```

---

## Quy ước khi phát triển

- **Import**: dùng alias `@/` thay cho đường dẫn tương đối dài (`@/shared/lib/http`).
- **Ranh giới feature**: code của feature A chỉ import từ `index.ts` (barrel) của feature B, hoặc từ `shared/`. Không import xuyên sâu vào `components/` của feature khác.
- **Logic nghiệp vụ** đặt trong `lib/` dưới dạng hàm thuần để dễ test, không đặt trong component.
- **Gọi API** chỉ qua `http` trong `api/`, không gọi `fetch`/`axios` trực tiếp trong component.
- **Quyền**: thêm quyền mới trong `guarded([...])` của router và `<Can>` ở UI, đồng thời backend phải kiểm tra lại.
- **Không đưa secret** vào biến `VITE_*` hoặc vào code.
- Trước khi tạo PR, chạy: `npm run typecheck && npm run lint && npx vitest run`.

---

## Tài liệu thiết kế

Thư mục [`docs/specs/`](../docs/specs/) (tiếng Việt) mô tả nghiệp vụ, API và hiện trạng triển khai từng phân hệ (đồng bộ .NET 10 + React 19):

| File | Nội dung |
|---|---|
| [F01-identity-authz.md](../docs/specs/F01-identity-authz.md) | Định danh SSO Keycloak, 9 vai trò RBAC, tách quyền SoD, ủy quyền & loại hồ sơ |
| [F02-customer.md](../docs/specs/F02-customer.md) | Khách hàng, chuẩn hóa MST, tổng quan 360° |
| [F03-workflow-engine.md](../docs/specs/F03-workflow-engine.md) | Động cơ Workflow động, màn duyệt hợp nhất 3 hàng & Duyệt & Ký |
| [F04-contract-addendum.md](../docs/specs/F04-contract-addendum.md) | Hợp đồng, Phụ lục, Ghi chú điều khoản trên PDF & ký điện tử |
| [F05-catalog-pricing.md](../docs/specs/F05-catalog-pricing.md) | Danh mục dịch vụ, Bảng giá ưu tiên 4 tầng & chống trùng ngày |
| [F06-volume.md](../docs/specs/F06-volume.md) | Sản lượng 2 bước (Yêu cầu KH ↔ Thực tế), Import CSV, đối soát & Khóa ký OTP |
| [F07-billing.md](../docs/specs/F07-billing.md) | Bảng thanh toán, Ghi nhận sai lệch & Tính lại, Billing Hold & điều chỉnh CREDIT/DEBIT |
| [F08-esign.md](../docs/specs/F08-esign.md) | Ký điện tử F08, SMS OTP, `/sms-inbox`, phân cấp tích xanh / mộc đỏ & Simulator |
| [F09-notification.md](../docs/specs/F09-notification.md) | Thông báo realtime, deep-link & tự đánh dấu đã đọc |
| [F10-audit.md](../docs/specs/F10-audit.md) | Nhật ký kiểm toán phân cấp phòng ban & kiểm tra toàn vẹn chuỗi băm SHA-256 |
| [F11-scheduler.md](../docs/specs/F11-scheduler.md) | Job định kỳ (ShedLock), nhắc hạn hợp đồng/bảng giá & quét SLA quá hạn |
