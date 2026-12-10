#!/usr/bin/env bash
# Git Bash front end for test-slot.ps1; see that file.
#   tools/test-slot.sh [-Slots N] -- dotnet test <args>
#
#   tools/test-slot.sh [-Slots N] --guards [--no-build] [dotnet args, e.g. -c Release]
# Run before every push (#5217): checks the generated-table merge driver,
# builds the solution, then runs the guard and
# inventory classes ([Trait("Category", "Guard")]; Majik.TestSupport/GuardClasses.cs
# says which those are) of each test project in turn. The run waits for a slot
# once and holds that one slot for every project (#5245), so it never queues
# again between projects; the build is outside the slot.
set -euo pipefail

dir=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
# The calling shell as a Windows process id, so the run stops when that shell dies
# (Git Bash breaks the Windows parent chain). Empty if the caller is not MSYS.
export MAJIK_TEST_SLOT_CALLER="$(cat "/proc/$PPID/winpid" 2>/dev/null)"
shell=$(command -v pwsh || command -v powershell) || {
    echo "test-slot: neither pwsh nor powershell is on PATH" >&2
    exit 127
}
wrapper=("$shell" -NoProfile -ExecutionPolicy Bypass -File "$(cygpath -w "$dir/test-slot.ps1")")

guards=
for argument in "$@"; do
    [[ $argument == -- ]] && break
    # --guards-held is this script calling itself inside the slot (below).
    [[ $argument == --guards || $argument == --guards-held ]] && guards=$argument
done
[[ $guards ]] || exec "${wrapper[@]}" "$@"

slots=()
build=1
extra=()
while (($#)); do
    case $1 in
        --guards | --guards-held) ;;
        --no-build) build= ;;
        -Slots) slots=(-Slots "${2-}"); shift ;;
        *) extra+=("$1") ;;
    esac
    shift
done

cd "$dir/.."
SECONDS=0
if [[ $guards == --guards ]]; then
    python=
    for candidate in python python3; do
        if "$candidate" -E -c 'import sys; sys.exit(sys.version_info < (3, 7))' >/dev/null 2>&1; then
            python=$candidate
            break
        fi
    done
    if [[ -z $python ]]; then
        echo "test-slot: Python 3.7 or newer is required on PATH for the generated-table merge self-test" >&2
        exit 127
    fi
    # Ignore PYTHONOPTIMIZE so the self-test's assertions always run.
    "$python" -E scripts/merge-rows.py --self-test
    if [[ $build ]]; then
        dotnet build Majik.sln --nologo -v quiet ${extra[@]+"${extra[@]}"}
        echo "test-slot: built in ${SECONDS}s"
    fi
    # Wait for one slot and run every project inside it: this script again, as
    # the wrapper's command. The wrapper calls below then find the slot held.
    exec "${wrapper[@]}" ${slots[@]+"${slots[@]}"} -- "$(cygpath -w "$BASH")" "$(cygpath -w "$dir/test-slot.sh")" \
        --guards-held --no-build ${extra[@]+"${extra[@]}"}
fi

failed=()
for project in *.Tests*/*.csproj; do
    started=$SECONDS
    "${wrapper[@]}" -- dotnet test "$project" --no-build --nologo \
        --filter Category=Guard ${extra[@]+"${extra[@]}"} && status=0 || status=$?
    # Stopped by Ctrl+C: the wrapper exits 130 itself, so bash would carry on.
    if ((status == 130)); then
        echo "test-slot: guards interrupted in ${project%%/*}" >&2
        exit 130
    fi
    ((status == 0)) || failed+=("${project%%/*}")
    echo "test-slot: ${project%%/*} guards took $((SECONDS - started))s"
done

if ((${#failed[@]})); then
    echo "test-slot: guards FAILED in ${failed[*]} (${SECONDS}s)"
    exit 1
fi
echo "test-slot: guards passed (${SECONDS}s)"
