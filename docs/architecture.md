# PeopleCore — Architecture

PeopleCore follows **Clean Architecture**: business rules live at the centre and have no knowledge of frameworks,
databases or HTTP. Outer layers depend on inner layers, never the reverse.

```mermaid
flowchart TB
    subgraph Outer[" "]
      API["PeopleCore.API<br/>controllers · middleware · auth · DI composition"]
      INF["PeopleCore.Infrastructure<br/>EF Core · SQL Server · Identity · JWT · Redis · email · background jobs"]
    end
    APP["PeopleCore.Application<br/>use-case services · DTOs · validators · interfaces · access rules"]
    DOM["PeopleCore.Domain<br/>entities · value objects · enums · domain exceptions · PayrollCalculator"]
    API --> APP
    API --> INF
    INF --> APP
    APP --> DOM
```

## Projects and responsibilities

### PeopleCore.Domain (no dependencies)
* **Entities** (`Entities/`): `Organization`, `Employee`, `Department`, `JobPosition`, onboarding/offboarding, attendance, leave, payroll, performance, policies, notifications, audit logs, refresh tokens.
* **Business rules as behaviour**, not services — e.g. `Employee.ChangeStatus` (status state machine + history), `AttendanceRecord.ClockIn/ClockOut/ApplyCorrection`, `LeaveBalance.Reserve/ConfirmReserved/ReleaseReserved/RestoreUsed`, `LeaveRequest.Create/Approve/Reject/Cancel`, `PayrollRecord.ApplyCalculation/Approve/MarkPaid/Cancel`, `PerformanceReview.Submit*/Approve`, `CompanyPolicy.Publish/Acknowledge`.
* **Domain service** `PayrollCalculator` — a pure, deterministic `decimal` calculator.
* **Value objects**: `OrganizationSettings` (owned type), `DateRange` (overlap, working-day counting).
* **Domain exceptions**: `DomainException` (with a machine-readable `Code`), `InvalidStatusTransitionException` → HTTP 422.
* `BaseEntity` (client-generated GUID keys, UTC timestamps) and `ITenantEntity` (marks tenant-owned data).

### PeopleCore.Application (depends on Domain)
* **Feature folders** (`Features/<Feature>/`) each containing request/response **DTOs** (records), **FluentValidation validators** and a **service** implementing the use cases (`EmployeeService`, `LeaveService`, `PayrollService`, …).
* **Abstractions** (`Common/Interfaces`): `IApplicationDbContext`, `ICurrentUser`, `IIdentityService`, `IAuthService`, `IAuditService`, `INotificationService`, `ICacheService`, `IEmailSender`.
* **Cross-cutting rules**: `AccessScope` (row-level visibility for managers/employees), `OrgClock` (time-zone handling), paging/sorting helpers with whitelisted sort fields, application exceptions (`NotFound`, `Forbidden`, `Conflict`, `AppValidation`, `Unauthorized`).
* Pragmatic choice: services use EF Core LINQ (`DbSet`, `IQueryable`) through `IApplicationDbContext` instead of a generic repository per entity — the DbContext already is a unit of work/repository, and wrapping every query would add indirection without value. Provider-specific concerns (SQL, transactions, Identity) stay in Infrastructure.

### PeopleCore.Infrastructure (depends on Application)
* **Persistence**: `AppDbContext` (Identity + HR tables), Fluent API configurations, conventions (decimal precision, enums as strings), **global tenant query filters**, **tenant write guard**, UTC timestamps, transactions (`IAppTransaction`), design-time factory, database initializer, development seeder, migrations.
* **Identity**: `ApplicationUser/Role`, `IdentityService` (invitations, roles, permissions, activation), `AuthService` (login, refresh rotation, logout, password flows), `JwtTokenService`, `CurrentUser` (claims → `ICurrentUser`).
* **Services**: `AuditService` (sanitized metadata), `DistributedCacheService` (Redis/in-memory, fault-tolerant), `DevelopmentEmailSender`.
* **Caching**: Redis health check.
* **BackgroundJobs**: notification dispatch, refresh-token cleanup, daily HR reminders/summaries.

### PeopleCore.API (composition root)
* Thin **controllers** under `/api/v1/...` — they only bind requests, apply authorization attributes and call application services.
* `ValidationFilter` runs FluentValidation for every action argument.
* `GlobalExceptionHandler` maps exceptions to consistent RFC 7807 problem details (`code`, `traceId`, `errors`).
* JWT bearer authentication (with active-user/security-stamp check), authorization policies, rate limiting, CORS, API versioning, Swagger, health checks, security headers, structured request logging.

## Request lifecycle

```mermaid
sequenceDiagram
    autonumber
    participant C as Client
    participant MW as Middleware (exception handler, headers, logging)
    participant Auth as JWT + rate limiter + policies
    participant Ctl as Controller + ValidationFilter
    participant Svc as Application service
    participant Scope as AccessScope
    participant Db as AppDbContext (tenant filters/guard)
    C->>MW: HTTP request
    MW->>Auth: authenticate (signature, lifetime, active user, security stamp)
    Auth->>Ctl: authorize role/policy
    Ctl->>Ctl: validate DTO (400 on failure)
    Ctl->>Svc: call use case
    Svc->>Scope: row-level visibility (manager/employee)
    Svc->>Db: LINQ query (filtered to caller's organization)
    Svc->>Svc: domain behaviour enforces business rules (422 on violation)
    Svc->>Db: SaveChanges (+ audit + notifications, same transaction)
    Db-->>Svc: committed
    Svc-->>Ctl: response DTO (never an entity)
    Ctl-->>C: JSON
```

## Multi-tenancy design

| Layer | Mechanism |
|---|---|
| Token | Users carry an `org_id` claim; Super Admins have none and may send `X-Organization-Id`. |
| `ICurrentUser` | Resolves the **effective organization** per request; background jobs run as a trusted *system* context. |
| Read path | `HasQueryFilter(e => BypassTenantFilter || e.OrganizationId == CurrentOrganizationId)` on **every** `ITenantEntity`, applied by reflection so new entities cannot forget it. Unauthenticated / unknown tenant → no rows. |
| Write path | `SaveChanges` stamps new tenant rows with the caller's organization, throws on writes to another organization and on changing `OrganizationId`. |
| Service layer | Organization-scoped uniqueness checks, references (department, manager, position) validated through filtered queries, `AccessScope` for intra-tenant visibility, 404 for out-of-scope ids. |
| Database | Composite unique indexes start with `OrganizationId`; every tenant table has a restrictive FK to `Organizations`. |

## Key design decisions

* **Client-generated GUIDs** (`ValueGeneratedNever`) — aggregates can be wired before saving and EF correctly inserts child entities added through navigations.
* **Optimistic concurrency** (`rowversion`) on attendance records, leave balances, leave requests and payroll records, plus **SERIALIZABLE** transactions around balance changes and payroll generation. No `EnableRetryOnFailure`, because the retrying execution strategy is incompatible with user-initiated transactions.
* **Audit and notifications are written in the same unit of work** as the change they describe; emails are delivered asynchronously by a background job (outbox-style).
* **Caching only non-sensitive reference data** (departments, job positions — salary ranges are redacted per caller after reading from cache —, leave types, organization profile). Balances and payroll are never cached.
* **Enums stored as strings** for readable data and stable migrations.
* **Status codes**: 400 validation, 401 authentication, 403 role/policy, 404 not found / other tenant / out of scope, 409 uniqueness or concurrency conflict, 422 business rule violation, 429 rate limit.
