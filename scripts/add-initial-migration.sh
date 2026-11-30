#!/usr/bin/env bash
# Generates the initial EF Core migration (run once, then commit the generated files).
# Requires the .NET 10 SDK. No database connection is needed to *create* a migration.
set -euo pipefail
cd "$(dirname "$0")/.."

dotnet tool update --global dotnet-ef --version "10.*"
export PATH="$PATH:$HOME/.dotnet/tools"
dotnet restore
dotnet ef migrations add InitialCreate \
  --project src/PeopleCore.Infrastructure \
  --startup-project src/PeopleCore.Infrastructure \
  --output-dir Migrations

echo "Migration created in src/PeopleCore.Infrastructure/Migrations."
echo "Apply with: dotnet ef database update --project src/PeopleCore.Infrastructure --startup-project src/PeopleCore.Infrastructure"
