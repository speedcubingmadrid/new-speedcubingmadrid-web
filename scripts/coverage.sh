#!/usr/bin/env bash
# Coverage for the whole repo. Usage: scripts/coverage.sh [dotnet|web|panel|all]  (default: all)
# .NET: coverlet collector (pinned in Directory.Packages.props) via coverage.runsettings -> coverage/dotnet
# Integration tests need Docker (Testcontainers). Output folder `coverage/` is git-ignored.
set -euo pipefail
cd "$(dirname "$0")/.."
what="${1:-all}"

if [[ "$what" == dotnet || "$what" == all ]]; then
  rm -rf coverage/dotnet
  dotnet test Ams.slnx --settings coverage.runsettings --collect "XPlat Code Coverage" --results-directory coverage/dotnet
  node scripts/coverage-summary.mjs dotnet coverage/dotnet
fi
for app in web panel; do
  if [[ "$what" == "$app" || "$what" == all ]]; then
    echo "== $app (vitest, v8)"
    (cd "$app" && npm run --silent coverage)
    node scripts/coverage-summary.mjs vitest "$app/coverage/coverage-summary.json"
  fi
done
