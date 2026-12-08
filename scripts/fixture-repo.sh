#!/usr/bin/env bash
# Materialises tests/fixtures/razor-pages-app as a throwaway git repository: base/ as the first commit on main, head/
# committed on feature/ai-change (checked out). Prints the repository's path. Same layout as the tests'
# FixtureRepository (tests/Shared/FixtureRepository.cs), for running the app on real symbols without a pull request:
#
#   repo=$(scripts/fixture-repo.sh)
#   dotnet run --project src/Lumen.App -- --local-repo "$repo@feature/ai-change..main" --capture docs/screenshots/code-area --capture-script "…"
#
# Usage: scripts/fixture-repo.sh [target-directory]   (default: a new folder under the temp directory)
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
fixture="$here/tests/fixtures/razor-pages-app"
target="${1:-$(mktemp -d "${TMPDIR:-/tmp}/lumen-fixture-repo-XXXXXX")}"

if [ -e "$target/.git" ]; then
  echo "fixture-repo: $target already holds a git repository; give an empty folder." >&2
  exit 1
fi

mkdir -p "$target"
g() { git -C "$target" -c core.autocrlf=false "$@"; }
g init -q -b main
g config core.autocrlf false
g config user.name Fixture
g config user.email fixture@example.invalid
cp -R "$fixture/base/." "$target/"
g add -A
g commit -q -m "Contoso Shop: base"
g checkout -q -b feature/ai-change
find "$target" -mindepth 1 -maxdepth 1 ! -name .git -exec rm -rf {} +
cp -R "$fixture/head/." "$target/"
g add -A
g commit -q -m "AI change: invoices, notes, bulk edit, dashboard"
echo "$target"
