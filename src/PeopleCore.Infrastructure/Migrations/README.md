# EF Core migrations

This folder holds the EF Core migrations for `AppDbContext` (SQL Server).

The initial migration is generated with the official tooling rather than written by hand, so the migration and
its model snapshot always match the Fluent API configuration exactly:

```bash
# from the repository root (requires the .NET 10 SDK)
./scripts/add-initial-migration.sh        # macOS / Linux
./scripts/add-initial-migration.ps1       # Windows PowerShell
```

This runs:

```bash
dotnet ef migrations add InitialCreate \
  --project src/PeopleCore.Infrastructure \
  --startup-project src/PeopleCore.Infrastructure \
  --output-dir Migrations
```

`DesignTimeDbContextFactory` (in `Persistence/DatabaseInitializer.cs`) lets the tooling build the context without
starting the API. Commit the generated `*_InitialCreate.cs`, `*_InitialCreate.Designer.cs` and
`AppDbContextModelSnapshot.cs` files.

Applying migrations:

* automatically — the API applies pending migrations at startup when `Database:InitializationMode=Migrate` (default);
* manually — `dotnet ef database update --project src/PeopleCore.Infrastructure --startup-project src/PeopleCore.Infrastructure`
  (set `ConnectionStrings__SqlServer` first).

Later schema changes: `dotnet ef migrations add <Name> --project src/PeopleCore.Infrastructure --startup-project src/PeopleCore.Infrastructure`.
CI fails if the model has changes that are not captured in a migration (`dotnet ef migrations has-pending-model-changes`).
