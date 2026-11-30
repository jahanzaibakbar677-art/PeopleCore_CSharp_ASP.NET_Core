# PeopleCore — Setup Guide

Step-by-step instructions for a developer who has never seen the project.

## 1. Install prerequisites

| Tool | Version | Check |
|---|---|---|
| .NET SDK | 10.0.100+ | `dotnet --list-sdks` |
| Docker Desktop (or Docker Engine + Compose v2) | recent | `docker compose version` |
| EF Core CLI (optional, installed by the script) | 10.x | `dotnet ef --version` |

On Windows, use PowerShell for the `.ps1` scripts; on macOS/Linux use the `.sh` scripts (`chmod +x scripts/*.sh` once).

## 2. Restore and build

```bash
cd 03_PeopleCore_CSharp_ASP.NET_Core
dotnet restore
dotnet build
```

If `restore` reports that a package version is unavailable, update the version in `Directory.Packages.props`
(all package versions are managed there) to the latest stable 10.0.x / current release and run again.

## 3. Generate the database migration (first time only)

```bash
./scripts/add-initial-migration.sh      # Windows: .\scripts\add-initial-migration.ps1
```

This creates `src/PeopleCore.Infrastructure/Migrations/*_InitialCreate.cs` and the model snapshot. Commit them.
(No database is needed to *create* a migration.)

## 4. Configure environment variables

```bash
cp .env.example .env        # Windows: copy .env.example .env
```

Edit `.env`:

* `SQLSERVER_SA_PASSWORD` — strong password (8+ chars with upper, lower, digit, symbol).
* `JWT_SIGNING_KEY` — random string of **at least 32 characters** (`openssl rand -base64 48`).
* Keep `SEED_ENABLED=true` for demo data in development.

## 5a. Start the full stack with Docker Compose

```bash
docker compose up -d --build
docker compose ps                     # sqlserver and redis should be "healthy"
docker compose logs -f api            # watch migrations + seeding
```

Open <http://localhost:8080/swagger>. Health: <http://localhost:8080/health/ready>.

## 5b. Or run the API from your IDE / CLI

1. Start only the infrastructure: `docker compose up -d sqlserver redis`.
2. Make the connection string match your SA password — either set it in user secrets:
   ```bash
   dotnet user-secrets --project src/PeopleCore.API set "ConnectionStrings:SqlServer" \
     "Server=localhost,1433;Database=PeopleCore;User Id=sa;Password=<your password>;TrustServerCertificate=True;Encrypt=False"
   ```
   or use `Your_strong_password123` as `SQLSERVER_SA_PASSWORD` locally (the value in `appsettings.Development.json`).
3. `dotnet run --project src/PeopleCore.API` → <http://localhost:5080/swagger>.

`appsettings.Development.json` enables seeding and Swagger and contains a development-only JWT key.

## 6. Apply migrations manually (optional)

The API applies pending migrations at startup (`Database__InitializationMode=Migrate`). To do it yourself:

```bash
export ConnectionStrings__SqlServer="Server=localhost,1433;Database=PeopleCore;User Id=sa;Password=<pwd>;TrustServerCertificate=True"
dotnet ef database update --project src/PeopleCore.Infrastructure --startup-project src/PeopleCore.Infrastructure
```

Set `Database__InitializationMode=None` if you prefer the API never to touch the schema.

## 7. Try it

1. In Swagger, `POST /api/v1/auth/login` with `hr.admin@northwind.dev` / `PeopleCore#2026`.
2. Click **Authorize**, paste the `accessToken`.
3. Call `GET /api/v1/employees`, `GET /api/v1/reports/dashboard`, …
4. Log in as `employee@northwind.dev` to clock in, request leave and read payslips; as `eng.manager@northwind.dev`
   to approve leave; as `hr.admin@contoso.dev` to see that Northwind data is invisible.

Development emails (invitations, password resets, notification copies) are written to the `dev-mail` volume
(Docker) or `.dev-mail/` (local) as `.eml` files, and logged.

## 8. Run the tests

```bash
./scripts/run-tests.sh                 # unit + integration (Docker must be running)
./scripts/run-tests.sh --unit-only     # unit only
```

Integration tests start their own SQL Server container through Testcontainers (first run downloads the
`mcr.microsoft.com/mssql/server:2022-latest` image, ~1.5 GB) and do not touch your development database.
Results are written to `TestResults/*.trx`.

## 9. Stop / clean up

```bash
docker compose down        # stop
docker compose down -v     # stop and delete the SQL Server data and dev-mail volumes
```

## Troubleshooting

| Symptom | Fix |
|---|---|
| `Jwt:SigningKey must be configured and at least 32 characters long` | Set `Jwt__SigningKey` / `JWT_SIGNING_KEY` |
| API log: `No EF Core migrations were found` | Run step 3, rebuild (`docker compose up -d --build`) |
| SQL Server container exits immediately | Password does not meet complexity rules, or < 2 GB RAM available to Docker |
| `Login failed for user 'sa'` | Connection string password differs from `SQLSERVER_SA_PASSWORD` |
| 401 after changing roles/password | Expected — security-stamp change invalidates existing tokens; log in again |
| 429 Too Many Requests | Rate limit; adjust `RateLimiting__*` for local load testing |
| Apple Silicon: SQL Server image fails | Enable Rosetta emulation in Docker Desktop or use `mcr.microsoft.com/azure-sql-edge` for local dev |

## CI

GitHub Actions (`.github/workflows/ci.yml`) runs on every push/PR: restore, build, unit tests, integration tests
(Docker is available on `ubuntu-latest`), EF Core pending-model-change check, test report, Docker image build.
