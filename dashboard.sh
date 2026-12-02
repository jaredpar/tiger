#!/usr/bin/env bash
set -euo pipefail

cd -- "$(dirname -- "${BASH_SOURCE[0]}")"

git fetch origin
git merge origin/main --ff-only
dotnet build src/Tiger.Dashboard/Tiger.Dashboard.csproj
exec dotnet artifacts/bin/Tiger.Dashboard/debug/dashboard.dll "$@"
