#!/usr/bin/env bash
set -euo pipefail

# Avalonia uses one dispatcher per process. Give the slow window tests their own
# processes on the same runner. Everything else, including new classes and
# projects, stays in the normal solution run.
remaining=
pids=()
run_windows() {
    local include= name
    for name in "$@"; do
        local class="Lumen.App.Tests.${name}Tests."
        include+="${include:+|}FullyQualifiedName~$class"
        remaining+="${remaining:+&}FullyQualifiedName!~$class"
    done
    dotnet test tests/Lumen.App.Tests -c Release --no-build --filter "$include" &
    pids+=("$!")
}

run_windows Navigation Dossier ReviewClient
run_windows MarkupAndBase Structure Context ReadingComfort
run_windows References RulerAndRename MainWindow DiffUpgradeAndWalkthrough CodeAreaKeys

# Keep the CPU-heavy formatter behind the engine timing tests.
status=0
dotnet test Lumen.slnx -c Release --no-build --filter "$remaining" || status=1
echo "Checking formatting"
dotnet format Lumen.slnx --verify-no-changes --no-restore || status=1
for pid in "${pids[@]}"; do
    wait "$pid" || status=1
done
exit "$status"
