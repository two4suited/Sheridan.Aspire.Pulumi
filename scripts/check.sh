#!/usr/bin/env bash
# The checks to run before merging: build, tests and the docs site. Needs the .NET SDK of global.json,
# the Pulumi CLI and Node.js 22 or later.
set -euo pipefail
cd "$(dirname "$0")/.."

# The tests that run the real CLI return early (and pass) when it is missing, so fail here instead.
command -v pulumi >/dev/null || { echo "Install the Pulumi CLI first: https://www.pulumi.com/docs/install/" >&2; exit 1; }
# Some tests assert the CLI's exact error text, for the version pinned in .github/workflows/test.yml.
pinned=$(sed -n 's/^ *pulumi-version: *//p' .github/workflows/test.yml)
[ "$(pulumi version)" = "v$pinned" ] || echo "Warning: the tests expect Pulumi $pinned, this is $(pulumi version)." >&2

# Pulumi looks up provider plugins through the GitHub API, which rate limits anonymous calls.
if [ -z "${GITHUB_TOKEN:-}" ] && command -v gh >/dev/null && token=$(gh auth token 2>/dev/null); then
  export GITHUB_TOKEN="$token"
fi

dotnet build Sheridan.Aspire.Pulumi.slnx -c Release
dotnet test Sheridan.Aspire.Pulumi.slnx -c Release --no-build --logger "console;verbosity=normal"
(cd docs && npm ci && npm run build)

echo "All checks passed."
