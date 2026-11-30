# Generates the initial EF Core migration (run once, then commit the generated files).
# Requires the .NET 10 SDK. No database connection is needed to *create* a migration.
$ErrorActionPreference = "Stop"
Set-Location (Join-Path $PSScriptRoot "..")

dotnet tool update --global dotnet-ef --version "10.*"
dotnet restore
dotnet ef migrations add InitialCreate `
    --project src/PeopleCore.Infrastructure `
    --startup-project src/PeopleCore.Infrastructure `
    --output-dir Migrations

Write-Host "Migration created in src/PeopleCore.Infrastructure/Migrations."
Write-Host "Apply it with:  dotnet ef database update --project src/PeopleCore.Infrastructure --startup-project src/PeopleCore.Infrastructure"
Write-Host "(or simply start the API: it applies pending migrations on startup when Database:InitializationMode=Migrate)"
