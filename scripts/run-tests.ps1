# Builds the solution and runs unit + integration tests. Integration tests need Docker running (Testcontainers SQL Server).
param([switch]$UnitOnly)
$ErrorActionPreference = "Stop"
Set-Location (Join-Path $PSScriptRoot "..")

dotnet build PeopleCore.sln -c Release
dotnet test tests/PeopleCore.UnitTests -c Release --no-build --logger "trx;LogFileName=unit.trx" --results-directory TestResults
if (-not $UnitOnly) {
    dotnet test tests/PeopleCore.IntegrationTests -c Release --no-build --logger "trx;LogFileName=integration.trx" --results-directory TestResults
}
