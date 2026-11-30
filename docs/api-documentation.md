# PeopleCore — API Reference (v1)

Base URL: `http://localhost:8080/api/v1` (Docker) or `http://localhost:5080/api/v1` (`dotnet run`).
Interactive documentation: **`/swagger`**. All endpoints except login/refresh/logout/forgot/reset-password and
health checks require `Authorization: Bearer <accessToken>`.

## Conventions

* JSON, camelCase, enums as strings (`"FullTime"`, `"PENDING"`), dates `yyyy-MM-dd`, times `HH:mm:ss`, instants UTC ISO-8601.
* **Paging**: `?page=1&pageSize=20` (max 100), **sorting**: `?sortBy=<field>&sortDirection=asc|desc` (whitelisted fields only).
  Paged responses: `{ "items": [...], "page": 1, "pageSize": 20, "totalCount": 57, "totalPages": 3, "hasNextPage": true }`.
* **Super Administrators** may send `X-Organization-Id: <guid>` to act inside one organization.
* **Errors** (RFC 7807):

```json
{
  "type": "https://httpstatuses.io/422",
  "title": "Business rule violation",
  "status": 422,
  "detail": "Insufficient leave balance: requested 6 day(s), available 5 day(s).",
  "instance": "/api/v1/leave/requests",
  "code": "insufficient_leave_balance",
  "traceId": "0HN8…"
}
```

| Status | Meaning |
|---|---|
| 400 | Validation failed — `errors: { "field": ["message"] }` |
| 401 | Missing/invalid/expired token, bad credentials |
| 403 | Authenticated but role/policy does not allow the action |
| 404 | Not found **or** belongs to another organization / outside your scope |
| 409 | Duplicate (unique constraint) or concurrent modification |
| 422 | Business rule violation (`code` identifies the rule) |
| 429 | Rate limit exceeded |

Role legend: **SA** Super Admin · **HR** HR Admin · **MGR** Manager · **EMP** any authenticated employee.

## Authentication — `/auth`

| Method | Path | Access | Description |
|---|---|---|---|
| POST | `/auth/login` | anonymous (rate-limited) | Email + password → tokens |
| POST | `/auth/refresh` | anonymous (rate-limited) | Rotate refresh token |
| POST | `/auth/logout` | anonymous | Revoke a refresh token |
| GET | `/auth/me` | EMP | Current user, organization, roles, permissions |
| GET / PUT | `/auth/me/profile` | EMP | Own employee profile / update phone, address, emergency contact |
| POST | `/auth/change-password` | EMP | Change password (revokes refresh tokens) |
| POST | `/auth/forgot-password` | anonymous | Always 202; emails a reset link if the account exists |
| POST | `/auth/reset-password` | anonymous | Reset password / accept onboarding invitation |

```http
POST /api/v1/auth/login
{ "email": "employee@northwind.dev", "password": "PeopleCore#2026" }
```
```json
200 OK
{
  "accessToken": "eyJhbGciOiJIUzI1NiIs…",
  "accessTokenExpiresAtUtc": "2026-11-19T11:45:00Z",
  "refreshToken": "q2hX…",
  "refreshTokenExpiresAtUtc": "2026-11-26T11:30:00Z",
  "tokenType": "Bearer",
  "user": {
    "userId": "6f1c…", "email": "employee@northwind.dev", "fullName": "Emily Carter",
    "organizationId": "1b0e…", "organizationName": "Northwind Dynamics", "employeeId": "a47d…",
    "roles": ["Employee"], "permissions": []
  }
}
```

## Organizations & users

| Method | Path | Access | Description |
|---|---|---|---|
| POST | `/organizations` | SA | Create (optional initial HR admin invitation) |
| GET | `/organizations` | EMP | SA: all; others: own organization |
| GET | `/organizations/{id}` | EMP (own) / SA | Details (cached) |
| PUT | `/organizations/{id}` | HR (own) / SA | Update profile |
| PUT | `/organizations/{id}/settings` | HR (own) / SA | Time zone, workday, grace minutes, currency, payroll rules |
| POST | `/organizations/{id}/activate` · `/deactivate` | SA | Toggle tenant |
| POST | `/organizations/{id}/administrators` | SA | Assign/invite HR admin |
| GET | `/users`, `/users/{id}` | HR / SA | List/search accounts (`?search=&role=`) |
| PUT | `/users/{id}/roles` | HR (Manager/Employee only) / SA | Replace roles |
| PUT | `/users/{id}/permissions` | HR / SA | Grant/revoke `salary.view` |
| POST | `/users/{id}/activate` · `/deactivate` | HR / SA | Suspend/activate account (revokes sessions) |

```http
POST /api/v1/organizations          (SA)
{ "name": "Fabrikam Retail", "code": "FAB", "industry": "Retail", "contactEmail": "hr@fabrikam.dev",
  "settings": { "timeZoneId": "Europe/London", "workdayStart": "09:00:00", "workdayEnd": "17:30:00",
                "lateGraceMinutes": 10, "earlyDepartureGraceMinutes": 10, "currencyCode": "GBP",
                "standardWorkingDaysPerMonth": 21, "deductUnpaidLeaveInPayroll": true, "policyAcknowledgmentDays": 14 },
  "adminEmail": "hr.lead@fabrikam.dev", "adminFullName": "Fabrikam HR Lead" }
```

## Employees — `/employees`

| Method | Path | Access | Description |
|---|---|---|---|
| POST | `/employees` | HR | Hire (history, onboarding checklist, invitation) |
| GET | `/employees` | EMP (scoped) | `search, departmentId, jobPositionId, managerId, status, employmentType, hiredFrom, hiredTo`, paging, `sortBy=lastName|firstName|employeeNumber|hireDate|status|workEmail|createdAt` |
| GET | `/employees/me` | EMP | Own profile |
| GET | `/employees/{id}` | scoped | Salary block only for HR/SA/`salary.view`/self; DOB, address, emergency contact only for HR/self |
| PUT | `/employees/{id}` | HR | Update (department/position/manager changes recorded in history) |
| DELETE | `/employees/{id}` | HR | Deactivate (status Suspended, account disabled) |
| POST | `/employees/{id}/status` | HR | Status transition (validated state machine) |
| GET | `/employees/{id}/history` | scoped | Employment history |

```http
POST /api/v1/employees
{
  "employeeNumber": "NWD-0100", "firstName": "Ada", "lastName": "Lovelace", "workEmail": "ada@northwind.dev",
  "phoneNumber": "+1 555 0142", "dateOfBirth": "1992-12-10", "hireDate": "2026-12-01",
  "departmentId": "<eng id>", "jobPositionId": "<swe id>", "managerId": "<marcus id>",
  "employmentType": "FullTime", "salaryStructureId": "<L2 id>", "createUserAccount": true, "startOnboarding": true
}
```
```json
201 Created  (Location: /api/v1/employees/7c1e…)
{ "id": "7c1e…", "employeeNumber": "NWD-0100", "fullName": …, "status": "Onboarding", "hasUserAccount": true,
  "salary": { "salaryStructureName": "Professional", "basicSalary": 5500.00, "currencyCode": "USD" }, … }
```

## Departments & job positions

| Method | Path | Access | Description |
|---|---|---|---|
| POST | `/departments` | HR | Create |
| GET | `/departments` | EMP | List (Redis-cached), `?includeInactive=true` |
| GET / PUT | `/departments/{id}` | EMP / HR | Read / update |
| DELETE | `/departments/{id}` | HR | Deactivate (only when no current employees) |
| PUT | `/departments/{id}/manager` | HR | Assign manager (grants Manager role) |
| POST | `/departments/{id}/employees` | HR | Bulk assign employees |
| GET | `/departments/{id}/employees` | MGR (own dept) / HR | Department employees |
| POST / GET | `/job-positions` | HR / EMP | Create / list (salary range redacted for unauthorized callers) |
| GET / PUT / DELETE | `/job-positions/{id}` | EMP / HR / HR | Read / update / deactivate |
| POST | `/job-positions/{id}/assign` | HR | Assign an employee |

## Onboarding & offboarding

| Method | Path | Access | Description |
|---|---|---|---|
| POST | `/onboarding` | HR | Create checklist (default 5 tasks or custom) |
| GET | `/onboarding` | scoped | `status, employeeId, overdue` |
| GET | `/onboarding/{id}` | scoped | Details |
| POST | `/onboarding/{id}/tasks` | HR | Add task |
| POST | `/onboarding/{id}/complete-task` | HR or the employee | `{ "taskId": "…", "notes": "…" }` — last task activates the employee |
| POST | `/offboarding` | HR | Initiate exit (`exitType`, `reason`, `lastWorkingDate`) |
| GET | `/offboarding`, `/offboarding/{id}` | HR | List / details |
| POST | `/offboarding/{id}/complete-task` | HR | Complete exit task |
| POST | `/offboarding/{id}/complete` | HR | Finalize: Resigned/Terminated, account deactivated |

## Attendance — `/attendance`

| Method | Path | Access | Description |
|---|---|---|---|
| POST | `/attendance/clock-in` · `/clock-out` | EMP | Optional `{ "notes": "…" }` |
| GET | `/attendance` | MGR / HR (scoped) | `employeeId, departmentId, from, to, status, lateOnly` |
| GET | `/attendance/me` | EMP | Own history |
| POST | `/attendance/corrections` | EMP | `{ "workDate": "2026-11-10", "clockIn": "09:00:00", "clockOut": "17:00:00", "reason": "…" }` |
| GET | `/attendance/corrections` | MGR / HR | Correction queue |
| POST | `/attendance/corrections/{id}/review` | MGR (team) / HR | `{ "approve": true, "note": "…" }` |
| POST | `/attendance/adjustments` | HR | Direct audited adjustment |
| GET | `/attendance/summary/daily` | MGR / HR | `?date=&departmentId=` present/late/early/on-leave/absent |
| GET | `/attendance/summary/monthly` | scoped | `?year=&month=&employeeId=` |

```json
POST /api/v1/attendance/clock-out → 200
{ "id": "…", "workDate": "2026-11-19", "clockInUtc": "2026-11-19T09:12:03Z", "clockOutUtc": "2026-11-19T17:40:10Z",
  "totalHours": 8.47, "status": "Late", "isLate": true, "isEarlyDeparture": false, "isAdjusted": false }
```

## Leave — `/leave`

| Method | Path | Access | Description |
|---|---|---|---|
| GET | `/leave/types` | EMP | Types with policies |
| POST | `/leave/types` | HR | Create type + policy |
| PUT | `/leave/types/{id}/policy` | HR | Configure policy |
| GET | `/leave/balances/me` | EMP | `?year=` |
| GET | `/leave/balances/{employeeId}` | MGR / HR (scoped) | Balances of an employee |
| POST | `/leave/balances/allocate` | HR | `{ "year": 2027, "carryForward": true }` |
| POST | `/leave/requests` | EMP | Submit |
| GET | `/leave/requests` | scoped | `status, employeeId, leaveTypeId, departmentId, from, to, awaitingMyApproval` |
| GET | `/leave/requests/{id}` | scoped | Details |
| POST | `/leave/requests/{id}/approve` | MGR (scope) / HR | Optional `{ "note": "…" }` |
| POST | `/leave/requests/{id}/reject` | MGR (scope) / HR | `{ "note": "reason (required)" }` |
| POST | `/leave/requests/{id}/cancel` | owner / HR | Pending, or approved before start date |

```http
POST /api/v1/leave/requests
{ "leaveTypeId": "…", "startDate": "2027-03-01", "endDate": "2027-03-05", "reason": "Family visit" }
```
```json
201 Created
{ "id": "…", "employeeName": "Emily Carter", "leaveTypeName": "Annual Leave", "startDate": "2027-03-01",
  "endDate": "2027-03-05", "days": 5.00, "status": "PENDING", … }
```

Rule codes (422): `insufficient_leave_balance`, `overlapping_leave`, `insufficient_notice`, `too_many_days`,
`leave_spans_years`, `no_working_days`, `self_approval`, `leave_already_reviewed`, `rejection_reason_required`,
`leave_already_started`, `cancellation_not_allowed`.

## Payroll — `/payroll`

| Method | Path | Access | Description |
|---|---|---|---|
| GET | `/payroll/salary-structures` | HR / SA / `salary.view` | Structures with components |
| POST / PUT | `/payroll/salary-structures[/{id}]` | HR / SA | Create / update (dry-run validated) |
| POST | `/payroll/salary-structures/assign` | HR / SA | `{ "employeeId", "salaryStructureId", "effectiveDate" }` |
| POST | `/payroll/periods` | HR / SA | Create period (no overlap) |
| GET | `/payroll/periods` | salary-authorized | List |
| POST | `/payroll/generate` | HR / SA | `{ "payrollPeriodId": "…", "employeeIds": null }` |
| POST | `/payroll/periods/{id}/approve` | HR / SA | Approve all CALCULATED records (except approver's own) |
| GET | `/payroll/records` | salary-authorized (scoped) | `payrollPeriodId, employeeId, departmentId, status` |
| GET | `/payroll/records/{id}` | own (approved/paid) or salary-authorized | Record |
| POST | `/payroll/records/{id}/approve` | HR / SA | CALCULATED → APPROVED |
| POST | `/payroll/records/{id}/mark-paid` | HR / SA | APPROVED → PAID (simulated; optional `paymentReference`) |
| POST | `/payroll/records/{id}/cancel` | HR / SA | `{ "reason": "…" }` (not PAID) |
| GET | `/payroll/me/payslips` | EMP | Own approved/paid records |
| GET | `/payroll/records/{id}/payslip` | own or salary-authorized | Payslip with line items |

```json
GET /api/v1/payroll/records/{id}/payslip → 200
{
  "organizationName": "Northwind Dynamics", "employeeName": "Emily Carter", "periodName": "December 2026",
  "currencyCode": "USD", "basicSalary": 5500.00,
  "allowances": [ { "name": "Housing allowance", "method": "PercentageOfBasic", "rate": 15.0000, "amount": 825.00 },
                  { "name": "Transport allowance", "method": "FixedAmount", "rate": 150.0000, "amount": 150.00 } ],
  "totalAllowances": 975.00, "grossSalary": 6475.00,
  "deductions": [ { "name": "Income tax (demo flat rate)", "method": "PercentageOfGross", "rate": 10.0000, "amount": 647.50 },
                  { "name": "Pension contribution", "method": "PercentageOfBasic", "rate": 5.0000, "amount": 275.00 } ],
  "totalDeductions": 922.50, "netSalary": 5552.50, "status": "APPROVED",
  "disclaimer": "Educational payroll calculation. Not a statutory tax or payroll-compliance computation for any jurisdiction."
}
```

## Performance — `/performance`

| Method | Path | Access | Description |
|---|---|---|---|
| POST / GET | `/performance/review-cycles` | HR / EMP | Create (optionally active) / list with completion counts |
| POST | `/performance/review-cycles/{id}/close` | HR | Close cycle |
| POST | `/performance/review-cycles/{id}/assign` | HR | Bulk assign (`employeeIds` or `departmentId`) |
| POST | `/performance/reviews` | HR | Assign one review (`cycleId`, `employeeId`, optional `reviewerEmployeeId`) |
| GET | `/performance/reviews`, `/performance/reviews/{id}` | participants / scoped / HR | Manager feedback hidden from the employee until approval |
| PUT | `/performance/reviews/{id}` | employee or reviewer | Submits the caller's step (self-assessment or manager review) |
| PUT | `/performance/reviews/{id}/self-assessment` · `/manager-review` | employee / reviewer | Explicit variants |
| POST | `/performance/reviews/{id}/approve` | HR | Finalize & publish to employee |

```http
PUT /api/v1/performance/reviews/{id}
{ "ratings": { "Communication": 4, "Technical skills": 5, "Teamwork": 4, "Productivity": 4,
               "Problem-solving": 5, "Leadership": 3 }, "comments": "Strong quarter." }
```

## Policies — `/policies`

| Method | Path | Access | Description |
|---|---|---|---|
| POST | `/policies` | HR | Create draft |
| GET | `/policies` | EMP | Employees: published only (with `acknowledgedByMe`) |
| GET / PUT | `/policies/{id}` | EMP / HR | Read / edit (editing a published policy creates a new version) |
| POST | `/policies/{id}/publish` · `/archive` | HR | Publish (optional `acknowledgmentDueDate`) / archive |
| POST | `/policies/{id}/acknowledge` | EMP | Acknowledge current version |
| GET | `/policies/{id}/acknowledgments` | HR | Who acknowledged and when |

## Notifications, reports, audit, system

| Method | Path | Access | Description |
|---|---|---|---|
| GET | `/notifications` | EMP | Own notifications (`unreadOnly`) |
| GET | `/notifications/unread-count` | EMP | Badge count |
| POST | `/notifications/{id}/read` · `/notifications/read-all` | EMP | Mark read |
| GET | `/reports/dashboard` | MGR / HR / SA | KPIs within scope (`scope`: department / organization / system) |
| GET | `/reports/employees` | MGR+ | `from,to` headcount, new hires, exits, turnover %, by status/type/department |
| GET | `/reports/departments/headcount` | MGR+ | Headcount per department |
| GET | `/reports/attendance` | MGR+ | `from,to,departmentId` totals, late arrivals, top late employees |
| GET | `/reports/leave` | MGR+ | `year` utilization per type, requests by status, pending count |
| GET | `/reports/payroll` | salary-authorized | Totals per period and status |
| GET | `/reports/performance` | MGR+ | Completion % and average rating per cycle |
| GET | `/audit-logs` | HR (own org) / SA | `action, entityType, entityId, actorUserId, fromUtc, toUtc` |
| GET / PUT | `/system/settings[/{key}]` | SA | System-wide settings |
| GET | `/health/live`, `/health/ready` | anonymous | Liveness / readiness (SQL Server, Redis) |
