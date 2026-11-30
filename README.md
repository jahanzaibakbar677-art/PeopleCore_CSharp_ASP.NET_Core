# PeopleCore — Enterprise HR & Employee Management API

**PeopleCore** is a multi-tenant HR platform backend built with **C#, ASP.NET Core Web API (.NET 10), Entity Framework Core and SQL Server**, following **Clean Architecture**. It manages organizations, employees, departments, job positions, onboarding/offboarding, attendance, leave, payroll, performance reviews, company policies, notifications, reports and audit logs — with strict role-based and tenant-level data isolation.

> Backend portfolio project 03 (global portfolio ID 07). Backend only — there is no UI; explore the API through Swagger UI.

---

## Contents

1. [Objectives](#objectives)
2. [Main features](#main-features)
3. [Technology stack](#technology-stack)
4. [Architecture overview](#architecture-overview)
5. [Folder structure](#folder-structure)
6. [Prerequisites](#prerequisites)
7. [Getting started](#getting-started) (Docker or local)
8. [Environment configuration](#environment-configuration)
9. [Database setup & EF Core migrations](#database-setup--ef-core-migrations)
10. [Running tests](#running-tests)
11. [Swagger UI](#swagger-ui)
12. [Demo accounts](#demo-accounts)
13. [Sample API requests](#sample-api-requests)
14. [Workflows](#workflows) — onboarding, attendance, leave approval, payroll
15. [Security](#security)
16. [Background processing](#background-processing)
17. [CI](#continuous-integration)
18. [Known limitations](#known-limitations)

Further documentation: [architecture](docs/architecture.md) · [database design](docs/database-design.md) · [API reference](docs/api-documentation.md) · [setup guide](docs/setup-guide.md)

---

## Objectives

* Demonstrate production-style **C# / ASP.NET Core** engineering beyond CRUD: workflows, state machines, transactions and financial calculations.
* Apply **Clean Architecture** with clear boundaries between Domain, Application, Infrastructure and API.
* Design a normalized **SQL Server** schema with **EF Core** Fluent API, constraints, indexes and migrations.
* Implement **secure authentication** (ASP.NET Core Identity + JWT + rotating refresh tokens) and **authorization** (roles, policies, permissions, tenant isolation).
* Back the behaviour with **automated tests** (xUnit, Moq, EF Core InMemory, WebApplicationFactory + Testcontainers SQL Server).

## Main features

| Area | Highlights |
|---|---|
| **Auth & users** | Login, JWT access tokens (15 min), rotating refresh tokens with reuse detection, logout/revocation, `me`, profile self-service, change password, forgot/reset password, invitation-based onboarding accounts, activation/deactivation, role assignment, fine-grained `salary.view` permission, lockout after 5 failed attempts |
| **Organizations** | Create/update/activate/deactivate tenants, per-organization settings (time zone, workday, grace periods, currency, payroll rules), HR-admin assignment |
| **Employees** | Hire with validation, search/filter/sort/paging, unique employee number & work email per organization, status state machine, employment history, restricted salary & private data |
| **Departments & positions** | CRUD, manager assignment (auto-grants Manager role), bulk employee assignment, headcount, salary ranges visible only to authorized users, Redis-cached lists |
| **Onboarding / offboarding** | Checklists with default tasks, deadlines, completion tracking (completing onboarding activates the employee), exit process with reasons, last working day, access revocation, history preserved |
| **Attendance** | Clock-in/out, late/early detection in the organization's time zone, total hours, daily & monthly summaries with absence tracking, employee correction requests, manager/HR review, audited HR adjustments |
| **Leave** | Leave types & configurable policies (allocation, notice, max consecutive days, negative balance, carry-forward), yearly allocation, balances (allocated/carried/used/pending), submit/approve/reject/cancel with overlap detection, serializable transactions and optimistic concurrency |
| **Payroll** | Salary structures with fixed / %-of-basic / %-of-gross components, periods, generation with unpaid-leave deduction, `decimal` money with deterministic rounding, DRAFT → CALCULATED → APPROVED → PAID (simulated) / CANCELLED, payslips, strict access rules |
| **Performance** | Review cycles, assignment (reviewer = manager), self-assessment, manager ratings across 6 categories, HR approval, confidentiality until approval |
| **Policies** | Draft/publish/archive, versioning on edit, employee acknowledgment per version, acknowledgment status reports |
| **Notifications** | Database-backed in-app notifications for every workflow, email copies via a development email sender (no paid service) |
| **Reports** | Dashboard, headcount, employee status/type, new hires & turnover, attendance & late arrivals, leave utilization, payroll summaries, review completion — aggregated in SQL and scoped by role/tenant |
| **Audit logs** | Actor, action, entity, timestamp, IP and sanitized metadata (never passwords, tokens or salary figures) |
| **Platform** | API versioning (`/api/v1`), OpenAPI/Swagger, RFC 7807 problem details, FluentValidation, rate limiting, CORS, security headers, health checks, structured logging, Docker Compose, GitHub Actions |

## Technology stack

| Concern | Technology |
|---|---|
| Language / runtime | C# (latest, `LangVersion=latest`), **.NET 10 (LTS)** |
| Web framework | ASP.NET Core Web API (controllers), Asp.Versioning |
| Data | **Microsoft SQL Server 2022**, **Entity Framework Core 10**, EF Core Migrations |
| Identity | **ASP.NET Core Identity** (password hashing, lockout, tokens) + **JWT bearer** |
| Caching | **Redis 7** via `IDistributedCache` (in-memory fallback) |
| Validation | FluentValidation |
| API docs | OpenAPI / Swashbuckle Swagger UI |
| Testing | **xUnit, Moq**, EF Core InMemory, **WebApplicationFactory**, **Testcontainers (SQL Server)** |
| DevOps | Docker, Docker Compose, GitHub Actions |

## Architecture overview

```mermaid
flowchart LR
    Client[[HTTP client / Swagger UI]] --> API
    subgraph API[PeopleCore.API]
      C[Controllers] --> F[Validation filter]
      MW[Exception handler · rate limiter · JWT auth · policies]
    end
    API --> APP
    subgraph APP[PeopleCore.Application]
      S[Use-case services] --> AS[AccessScope]
      S --> V[DTOs + validators]
      I[[Interfaces: IApplicationDbContext, ICurrentUser, ICacheService ...]]
    end
    APP --> DOM
    subgraph DOM[PeopleCore.Domain]
      E[Entities + business rules] --- PC[PayrollCalculator]
    end
    INF[PeopleCore.Infrastructure] -.implements.-> I
    INF --> SQL[(SQL Server)]
    INF --> R[(Redis)]
    INF --> BG[Hosted background jobs]
```

Dependencies point inwards: **Domain** has no dependencies; **Application** depends on Domain (and EF Core abstractions for `DbSet`/`IQueryable`); **Infrastructure** implements Application interfaces; **API** composes everything. See [docs/architecture.md](docs/architecture.md).

## Folder structure

```text
03_PeopleCore_CSharp_ASP.NET_Core/
├── src/
│   ├── PeopleCore.API/              Controllers, middleware, filters, startup extensions, Program.cs
│   ├── PeopleCore.Application/      Features/* (DTOs, validators, services), Common (paging, access scope, exceptions, interfaces)
│   ├── PeopleCore.Domain/           Entities, enums, value objects, domain exceptions, PayrollCalculator
│   └── PeopleCore.Infrastructure/   Persistence (DbContext, Fluent API, seed), Identity (JWT, auth), Caching, Services, BackgroundJobs, Migrations
├── tests/
│   ├── PeopleCore.UnitTests/        Domain rules + application services (Moq, EF InMemory) + security infrastructure
│   └── PeopleCore.IntegrationTests/ Full HTTP tests against SQL Server in Docker (Testcontainers)
├── docs/                            architecture, database design, API reference, setup guide
├── scripts/                         add-initial-migration (.sh/.ps1), run-tests (.sh/.ps1)
├── .github/workflows/ci.yml
├── Dockerfile · docker-compose.yml · .env.example
├── Directory.Build.props · Directory.Packages.props · global.json · PeopleCore.sln
└── README.md · LICENSE
```

## Prerequisites

* [.NET 10 SDK](https://dotnet.microsoft.com/download) (10.0.100 or later)
* [Docker Desktop](https://www.docker.com/products/docker-desktop/) (for SQL Server/Redis and the integration tests)
* Optional: `dotnet-ef` tool (`dotnet tool install --global dotnet-ef`)

## Getting started

### 1. Create the initial migration (one time)

The migration is generated with the official EF Core tooling (see [Known limitations](#known-limitations)):

```bash
./scripts/add-initial-migration.sh          # or: ./scripts/add-initial-migration.ps1 on Windows
```

Commit the generated files in `src/PeopleCore.Infrastructure/Migrations/`.

### 2a. Run everything with Docker Compose

```bash
cp .env.example .env            # Windows: copy .env.example .env  — then edit the values
docker compose up -d --build
docker compose logs -f api      # wait for "Applying EF Core migrations..." and "Development data seeded"
```

* API: <http://localhost:8080> · Swagger UI: <http://localhost:8080/swagger>
* Health: <http://localhost:8080/health/live>, <http://localhost:8080/health/ready>
* Stop: `docker compose down` (add `-v` to delete the database volume)

### 2b. Run the API locally (SQL Server + Redis in Docker)

```bash
docker compose up -d sqlserver redis
# appsettings.Development.json expects SA password "Your_strong_password123" on localhost:1433 —
# either use that value in .env for local development or override the connection string:
#   export ConnectionStrings__SqlServer="Server=localhost,1433;Database=PeopleCore;User Id=sa;Password=<yours>;TrustServerCertificate=True"
dotnet run --project src/PeopleCore.API
```

Swagger UI opens at <http://localhost:5080/swagger>. In Development the API applies migrations and seeds demo data on startup.

## Environment configuration

Configuration uses standard ASP.NET Core sources; every key can be supplied as an environment variable (`Section__Key`).

| Key | Purpose | Default |
|---|---|---|
| `ConnectionStrings__SqlServer` | SQL Server connection string | *(required)* |
| `ConnectionStrings__Redis` | Redis endpoint; empty → in-memory cache | empty |
| `Jwt__SigningKey` | HMAC key, **32+ chars** (startup fails otherwise) | *(required)* |
| `Jwt__Issuer` / `Jwt__Audience` | Token issuer/audience | `PeopleCore` / `PeopleCore.Clients` |
| `Jwt__AccessTokenMinutes` / `Jwt__RefreshTokenDays` | Token lifetimes | 15 / 7 |
| `Database__InitializationMode` | `Migrate` (apply migrations on startup) or `None` | `Migrate` |
| `Seed__Enabled` / `Seed__DemoPassword` | Development demo data | false / `PeopleCore#2026` |
| `Swagger__Enabled` | Serve Swagger UI | true in Development |
| `Cors__AllowedOrigins__0..n` | Allowed browser origins | none (deny) |
| `RateLimiting__AuthPermitLimit` / `__GlobalPermitLimit` | Requests per minute (auth per IP / general per user) | 10 / 300 |
| `App__PasswordResetUrl` | Front-end page used in reset/invite emails | `http://localhost:3000/reset-password` |
| `Email__PickupDirectory` | Folder where the dev email sender writes `.eml` files | empty (log only) |
| `BackgroundJobs__*` | Enable/intervals of hosted jobs | enabled |

No real secrets are committed; `.env` is git-ignored.

## Database setup & EF Core migrations

* Schema: 30+ tables (Identity + HR), GUID keys, `decimal(18,2)` money, `date`/`time` types, unique/filtered indexes, check constraints and restrictive foreign keys — see [docs/database-design.md](docs/database-design.md).
* Create a migration: `dotnet ef migrations add <Name> --project src/PeopleCore.Infrastructure --startup-project src/PeopleCore.Infrastructure`
* Apply: start the API (`Database__InitializationMode=Migrate`) or run `dotnet ef database update --project src/PeopleCore.Infrastructure --startup-project src/PeopleCore.Infrastructure` with `ConnectionStrings__SqlServer` set.
* The application never calls `EnsureCreated` outside the integration-test environment.

## Running tests

```bash
./scripts/run-tests.sh               # build + unit + integration tests (Docker must be running)
./scripts/run-tests.sh --unit-only   # unit tests only, no Docker needed
# or directly
dotnet test tests/PeopleCore.UnitTests
dotnet test tests/PeopleCore.IntegrationTests
```

* **Unit tests (113 cases)** — payroll calculation & rounding, leave balance/request rules, attendance, employee status machine, onboarding/offboarding, reviews, policies; application services with Moq + EF InMemory (leave, attendance, payroll, employees) using the real `AppDbContext` so tenant filters are exercised; JWT/refresh-token/audit sanitization; validators.
* **Integration tests (34 cases)** — boot the real API with `WebApplicationFactory` against **SQL Server 2022 in Docker (Testcontainers)**, seed the demo tenants and call the HTTP endpoints: login/refresh/logout, role restrictions, employee CRUD & validation, cross-tenant isolation, attendance & corrections with audit trail, leave approval/cancellation with balance checks, payroll amounts & payslip access, reviews, policies, reports, health and OpenAPI.

## Swagger UI

`/swagger` (e.g. <http://localhost:8080/swagger>). Call `POST /api/v1/auth/login`, copy `accessToken`, click **Authorize**, paste it. Super Administrators can fill the optional `X-Organization-Id` header to act inside one organization.

## Demo accounts

Development-only, **fake** data, created by the seeder (`Seed__Enabled=true`). Password for all: **`PeopleCore#2026`** (override with `Seed__DemoPassword`).

| Role | Email | Organization | Notes |
|---|---|---|---|
| Super Administrator | `superadmin@peoplecore.dev` | — (all) | Uses `X-Organization-Id` to work inside a tenant |
| HR Administrator | `hr.admin@northwind.dev` | Northwind Dynamics | Hannah Reyes, HR Manager |
| Department Manager | `eng.manager@northwind.dev` | Northwind Dynamics | Marcus Chen, manages Engineering |
| Employee | `employee@northwind.dev` | Northwind Dynamics | Emily Carter, reports to Marcus |
| Employee | `liam.walker@northwind.dev` | Northwind Dynamics | Liam Walker, reports to Marcus |
| HR Administrator | `hr.admin@contoso.dev` | Contoso Health | Second tenant — demonstrates isolation |
| Employee | `employee@contoso.dev` | Contoso Health | James Okafor |

Seed contents: 2 organizations, 6 departments, 10 job positions, 18 employees (one onboarding, one former), 6 salary structures, leave types/policies/balances/requests, 10 days of attendance, last month's payroll (Northwind paid, Contoso calculated), 3 policies with acknowledgments, an active review cycle with reviews, notifications and system settings.

## Sample API requests

```bash
# Login
curl -s -X POST http://localhost:8080/api/v1/auth/login -H "Content-Type: application/json" \
  -d '{"email":"employee@northwind.dev","password":"PeopleCore#2026"}'
TOKEN=<accessToken>

# Clock in / out
curl -s -X POST http://localhost:8080/api/v1/attendance/clock-in  -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" -d '{}'
curl -s -X POST http://localhost:8080/api/v1/attendance/clock-out -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" -d '{}'

# Leave balance and a leave request
curl -s http://localhost:8080/api/v1/leave/balances/me -H "Authorization: Bearer $TOKEN"
curl -s -X POST http://localhost:8080/api/v1/leave/requests -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"leaveTypeId":"<ANNUAL type id>","startDate":"2027-03-01","endDate":"2027-03-02","reason":"Family visit"}'

# My payslips
curl -s http://localhost:8080/api/v1/payroll/me/payslips -H "Authorization: Bearer $TOKEN"

# HR: search employees
curl -s "http://localhost:8080/api/v1/employees?search=carter&status=Active&sortBy=lastName&page=1&pageSize=20" -H "Authorization: Bearer $HR_TOKEN"
```

More examples with responses: [docs/api-documentation.md](docs/api-documentation.md).

## Workflows

### Employee onboarding

1. HR `POST /employees` (status **Onboarding**). PeopleCore records a *Hired* history entry, creates an onboarding checklist (5 default tasks, due in 14 days) and, if `createUserAccount=true`, an Identity account **without a password** + an invitation email with a password-setup link.
2. The new hire sets a password via `POST /auth/reset-password` (invitation token), logs in and completes tasks with `POST /onboarding/{id}/complete-task` (HR can complete tasks too).
3. When the last task is completed the record becomes **Completed** and the employee **Active**; HR is notified. Overdue checklists trigger daily reminders.

### Attendance

* `clock-in` → record for the **organization-local** work day; late if after `WorkdayStart + LateGraceMinutes`. A filtered unique index guarantees one open session per employee.
* `clock-out` → requires an open session; computes `TotalHours` (2 decimals) and early departure.
* Employees request corrections (`POST /attendance/corrections`, local times); their manager or HR reviews them (never the requester). HR can adjust directly (`POST /attendance/adjustments`). Original and new values are stored and every approved correction/adjustment is **audited**.
* Summaries: `GET /attendance/summary/daily` (present/late/early/on-leave/absent) and `/summary/monthly`.

### Leave approval

```mermaid
stateDiagram-v2
    [*] --> PENDING: submit (days reserved as Pending)
    PENDING --> APPROVED: manager/HR approves (Pending → Used)
    PENDING --> REJECTED: manager/HR rejects with reason (Pending released)
    PENDING --> CANCELLED: employee/HR cancels (Pending released)
    APPROVED --> CANCELLED: cancel before start date (Used restored)
    REJECTED --> [*]
    CANCELLED --> [*]
```

Rules: working days only (weekends excluded) · no overlap with pending/approved requests · balance check (`Allocated + CarriedOver − Used − Pending`, optional negative allowance) · notice period & max consecutive days per policy · no self-approval · managers only within their departments/direct reports · SERIALIZABLE transaction + rowversion on balance and request, so duplicate approvals and concurrent submissions fail with 409/422 instead of corrupting balances.

### Payroll calculation

```mermaid
flowchart LR
    A[Create period] --> B[Generate]
    B -->|per employee| C{Salary structure?}
    C -- no --> W[Warning]
    C -- yes --> D[Basic + allowances = Gross]
    D --> E[Deductions: fixed, % basic, % gross, unpaid leave]
    E --> F[Net = Gross − Deductions]
    F --> G[CALCULATED]
    G -->|HR approves, not own record| H[APPROVED → payslip visible]
    H -->|simulated payment| I[PAID]
    G & H -.-> X[CANCELLED]
```

* Gross = Basic + Σ allowances (fixed or % of basic) · Deductions = fixed, % of basic or % of gross · Unpaid leave = Basic ÷ standard working days × approved unpaid days (configurable) · Net = Gross − Deductions.
* All amounts are `decimal`; each line is rounded to 2 places (half away from zero) before totals, so totals always equal the sum of lines. Database check constraints enforce `Gross = Basic + Allowances` and `Net = Gross − Deductions ≥ 0`.
* Re-generation recalculates DRAFT/CALCULATED records only; APPROVED/PAID are locked. Amounts are snapshotted per record with line items.
* **Educational workflow — not a statutory tax/payroll engine for any country.**

## Security

* ASP.NET Core Identity password hashing, strong password policy, lockout (5 attempts / 15 min).
* Short-lived JWTs (15 min) validated for issuer, audience, signature and lifetime; each request also checks that the user is still active and the **security stamp** is unchanged (deactivation, role/permission changes and password resets invalidate existing tokens immediately).
* Refresh tokens: 384-bit random values, only SHA-256 hashes stored, rotated on every use, **reuse detection revokes the whole token family**, revoked on logout/password change/deactivation, cleaned up by a background job.
* Authorization: roles (`SuperAdmin`, `HRAdmin`, `Manager`, `Employee`) + policies (`HrOrAbove`, `ManagerOrAbove`, `CanViewSalary`, `CanManagePayroll`, …) + permission claims + row-level `AccessScope` (manager → own departments/direct reports, employee → self).
* **Tenant isolation at the data-access level**: global EF Core query filters on every tenant entity and a SaveChanges guard that stamps new rows with the caller's organization and blocks cross-tenant writes or re-parenting. Cross-tenant ids return **404** (existence is never revealed).
* Sensitive data: salary/payroll visible only to HR, Super Admin, explicitly authorized users and the employee themself; DOB/address/emergency contacts hidden from managers; payslips only after approval; audit metadata is sanitized; logs never include bodies or tokens.
* Rate limiting (auth endpoints per IP, global per user), CORS allow-list, security headers, HSTS outside development, RFC 7807 errors without stack traces.

## Background processing

Hosted services (`BackgroundJobs__Enabled`):

| Job | Interval | Work |
|---|---|---|
| `NotificationDispatchJob` | 30 s | Emails notifications flagged for email (payroll, leave decisions, onboarding, policy reminders) via `IEmailSender`, with retry counting |
| `RefreshTokenCleanupJob` | 6 h | Deletes expired and long-revoked refresh tokens |
| `HrReminderJob` | hourly check, runs once per day | Onboarding deadline reminders, stale leave-request reminders (> 48 h), policy acknowledgment reminders, daily HR summary per organization |

## Continuous integration

`.github/workflows/ci.yml`: setup .NET from `global.json` → restore → build (Release) → unit tests with coverage → integration tests (Testcontainers SQL Server on the GitHub runner's Docker) → EF Core pending-model-changes check → test report & artifacts → Docker image build. No deployment.

## Known limitations

* **Build and tests were not executed in the authoring environment.** The project was written in a sandbox without the .NET SDK or internet access (NuGet unreachable), so `dotnet build`, `dotnet test`, Docker and the EF Core tooling could not be run there. Run `./scripts/run-tests.sh` locally (or push to GitHub to run CI) and fix any compile issues that surface — package versions in `Directory.Packages.props` may also need a bump to the latest 10.0.x patch.
* **EF Core migration must be generated once** with `scripts/add-initial-migration` (it needs the .NET SDK). Until then the API logs an error at startup instead of creating tables (by design — no `EnsureCreated` fallback).
* Payroll is educational: flat demo tax rate, no statutory rules, no real payment integration (payments are simulated).
* Weekends (Sat/Sun) are non-working days; public holidays and custom work weeks are not modelled.
* Leave requests cannot span calendar years; partial (half) days are not supported.
* The development email sender logs/writes `.eml` files; plug a real SMTP/provider implementation of `IEmailSender` for production.
* Access tokens are validated against the database on each request (active user + security stamp) — simple and secure, but one extra indexed query per request.
* Background jobs run in-process; with multiple API replicas the daily reminder job relies on a database marker to avoid duplicates but is not a distributed scheduler.

## License

MIT — see [LICENSE](LICENSE).
