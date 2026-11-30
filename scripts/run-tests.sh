#!/usr/bin/env bash
# Builds the solution and runs unit + integration tests. Integration tests need Docker (Testcontainers SQL Server).
# Usage: scripts/run-tests.sh [--unit-only]
set -euo pipefail
cd "$(dirname "$0")/.."

dotnet build PeopleCore.sln -c Release
dotnet test tests/PeopleCore.UnitTests -c Release --no-build --logger "trx;LogFileName=unit.trx" --results-directory TestResults
if [[ "${1:-}" != "--unit-only" ]]; then
  dotnet test tests/PeopleCore.IntegrationTests -c Release --no-build --logger "trx;LogFileName=integration.trx" --results-directory TestResults
fi
