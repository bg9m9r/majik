#!/usr/bin/env bash
# Git Bash front end for test-slot.ps1; see that file.
#   tools/test-slot.sh [-Slots N] -- dotnet test <args>
set -euo pipefail

dir=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
# The calling shell as a Windows process id, so the run stops when that shell dies
# (Git Bash breaks the Windows parent chain). Empty if the caller is not MSYS.
export MAJIK_TEST_SLOT_CALLER="$(cat "/proc/$PPID/winpid" 2>/dev/null)"
shell=$(command -v pwsh || command -v powershell) || {
    echo "test-slot: neither pwsh nor powershell is on PATH" >&2
    exit 127
}
exec "$shell" -NoProfile -ExecutionPolicy Bypass -File "$(cygpath -w "$dir/test-slot.ps1")" "$@"
