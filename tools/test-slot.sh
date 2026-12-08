#!/usr/bin/env bash
# Git Bash front end for test-slot.ps1; see that file.
#   tools/test-slot.sh [-Slots N] -- dotnet test <args>
set -euo pipefail

dir=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
shell=$(command -v pwsh || command -v powershell) || {
    echo "test-slot: neither pwsh nor powershell is on PATH" >&2
    exit 127
}
exec "$shell" -NoProfile -ExecutionPolicy Bypass -File "$(cygpath -w "$dir/test-slot.ps1")" "$@"
