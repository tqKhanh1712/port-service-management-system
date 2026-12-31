# PortFlow: Port Service Management System

[![CI](https://github.com/tqKhanh1712/port-service-management-system/actions/workflows/ci.yml/badge.svg)](https://github.com/tqKhanh1712/port-service-management-system/actions/workflows/ci.yml)

PortFlow manages the commercial side of a port services company in one system: customers, contracts and addenda, price lists, monthly service volumes, payment sheets, multi-step approvals, e-signing and a tamper-evident audit log.

University team project (7 members), October to December 2026. The user interface and the module specifications are in Vietnamese.

![Volume reconciliation screen: what the customer requested against what the port handled](docs/images/volume-reconciliation.png)

## My contribution

I am [@tqKhanh1712](https://github.com/tqKhanh1712). I was the main developer of two modules, from database to UI:

**Volume (F06): recording and closing monthly service volumes**
- Two-step records that link a customer's request to the quantity the port actually handled, and flag every mismatch for reconciliation.
- Period lifecycle (open, locked, reopened) with separate rights for operations staff and the operations lead. Billing can place a hold on a locked period so its numbers cannot change underneath an invoice.
- CSV and XLSX import in two phases: the whole file is validated first, then committed as a batch. Duplicate files are detected by SHA-256 hash.
- PostgreSQL exclusion constraint and triggers, so overlapping periods and edits to locked periods are rejected even outside the application.

**Audit (F10): append-only history shared by the business modules**
- Each entry stores the SHA-256 hash of the previous one. A verify endpoint walks the chain and reports the first entry that was altered or removed.
- Entries are written in the same transaction as the business change, and a trigger blocks updates and deletes.
- Field-level before/after diffs are captured by an EF Core interceptor. Events delivered twice are recorded once.
- Search, per-document timeline and CSV export, limited to what each role and department may see. I built the UI for this module together with a teammate.

**Analysis for both modules**
- Wrote the specifications ([F06](docs/specs/F06-volume.md), [F10](docs/specs/F10-audit.md)) and the [business analysis](docs/ba/README.md): stakeholders, user stories with acceptance criteria, BPMN processes, requirement-to-test traceability and a gap analysis.

Code: [`backend/src/Volume`](backend/src/Volume), [`backend/src/Audit`](backend/src/Audit), [`frontend/src/features/volume`](frontend/src/features/volume), [`frontend/src/features/audit`](frontend/src/features/audit).

## Team credit

PortFlow was designed and built by a team of seven students. The other modules (Identity, Customer, Workflow, Contract, Pricing, Billing, E-sign and Notification) were built mainly by my teammates, who also contributed to Volume and Audit.

The team developed the backend and frontend in two repositories, which hold the full commit history: [portflow-api](https://github.com/hdthuan23/portflow-api) and [portflow-web](https://github.com/hdthuan23/portflow-web). This repository brings both parts and the specifications together.

## Architecture

The backend is a modular monolith. Each module owns its own PostgreSQL schema, and modules that others depend on expose a separate `.Api` project.

```mermaid
flowchart LR
    Web["React SPA"] -->|REST, SignalR| Host["PortFlow.Host<br/>ASP.NET Core"]
    Web -->|OIDC + PKCE| KC["Keycloak"]
    Host -->|JWT keys, user sync| KC
    Host --> PG[("PostgreSQL")]
    Host -->|outbox events| MQ["RabbitMQ"]
    Host -->|documents| S3[("MinIO")]
    Host <-->|sign requests, webhooks| Sim["E-sign simulator"]
```

| Area | What it does |
| --- | --- |
| Identity | Keycloak login, 9 roles, department data scope, separation of duties, delegation |
| Customer | Customer records, tax code checks, customer overview |
| Workflow | Configurable multi-step approval, inbox, deadlines |
| Contract | Contracts, addenda, versions and terms by effective date |
| Pricing | Service catalogue and price lists resolved across four levels |
| **Volume** | Service volumes, reconciliation, period locking |
| Billing | Payment sheets, recalculation, credit and debit adjustments |
| E-sign | Signing sessions with SMS OTP, against a local simulator |
| Notification | Real-time notifications |
| **Audit** | Hash-chained history, search, export, verification |

Cross-cutting pieces include a transactional outbox, idempotent write endpoints, optimistic concurrency and database-backed job locks.

**Stack:** .NET 10, ASP.NET Core, EF Core, Dapper, SignalR, PostgreSQL 17, Flyway, RabbitMQ, MinIO, Keycloak 26, React 19, TypeScript, Vite, Ant Design, TanStack Query, Docker Compose, xUnit, Testcontainers, ArchUnitNET, Vitest.

## Run it locally

You need Docker, the .NET 10 SDK and Node.js 22.12 or newer.

```bash
# 1. PostgreSQL, Keycloak, RabbitMQ, MinIO, migrations and demo data
cd backend
docker compose --profile auth up -d

# 2. API and background worker on :8080
dotnet run --project src/PortFlow.Host --launch-profile dev

# 3. E-sign simulator on :8090 (second terminal, in backend/)
dotnet run --project src/PortFlow.ESign.Simulator --launch-profile dev

# 4. Web app on :5173 (third terminal, in frontend/)
npm ci
cp .env.example .env.local
npm run dev
```

Open <http://localhost:5173> and sign in with password `Portflow@123`:

| User | Role | Try |
| --- | --- | --- |
| `ops01` | Operations | Record or import volumes |
| `opslead` | Operations lead | Reconcile, lock and sign a period |
| `acc01` | Accountant | Create a payment sheet |
| `director` | Director | Approve documents, search the audit log |
| `admin` | Administrator | Edit workflows, verify the audit chain |

OTP codes for signing appear at <http://localhost:5173/sms-inbox>. All accounts, passwords and keys in this repository are for local development only.

## Tests

```bash
# in backend/
dotnet test --filter "Category!=Integration&Category!=Keycloak"   # unit and architecture
dotnet test --filter "Category=Integration&Category!=Keycloak"    # real PostgreSQL, RabbitMQ and MinIO (needs Docker)
dotnet test --filter "Category=Keycloak"                          # real Keycloak (needs Docker)

# in frontend/
npm run lint && npm run build && npx vitest run
```

Architecture tests fail the build when a covered module reaches into another module's internals, or when an endpoint does not declare its authorization.

Volume and Audit are tested over HTTP against a real PostgreSQL. The tests cover simultaneous requests (overlapping periods, a billing hold racing a reopen, double import commits), direct SQL edits of a locked period, and altered or deleted audit entries.

## More screenshots

| Audit timeline of a volume period | Approval workflows |
| --- | --- |
| ![Audit timeline](docs/images/audit-timeline.png) | ![Workflow definitions](docs/images/workflow-definitions.png) |

![Contract list](docs/images/contracts.png)

## Repository layout

```
backend/    .NET solution, SQL migrations, Docker Compose
frontend/   React application
docs/specs/ Module specifications F01 to F11 (Vietnamese)
docs/ba/    Business analysis of Volume and Audit (Vietnamese, English summary)
```

More detail: [backend README](backend/README.md) and [frontend README](frontend/README.md) (Vietnamese).
