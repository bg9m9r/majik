#!/usr/bin/env bash
# #5343 — regenerate the ability catalog (Majik.Core/CardData/Catalog/rows.tsv, families.tsv,
# summary.tsv) from the pool, the done records and the family readers, and print the summary.
#
#   tools/catalog.sh [--history FILE]
#
# --history FILE appends one line to FILE (date, commit and every figure of the summary); the file
# is created with its header row. The scheduled workflow (.github/workflows/catalog-history.yml)
# keeps the history on the `metrics` branch; nothing is appended per merge.
set -euo pipefail

root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
history=
while (($#)); do
    case $1 in
        --history) history=${2:?--history needs a file}; shift 2 ;;
        *) echo "usage: tools/catalog.sh [--history FILE]" >&2; exit 2 ;;
    esac
done

cd "$root"
# The catalog reads the records embedded in Majik.Core: build first.
dotnet build Majik.Core.Api.Tests --nologo -v q -clp:ErrorsOnly
# On a developer PC the run takes a test slot; the scheduled workflow (CI) has a machine of its own.
slot=(tools/test-slot.sh --)
[[ -z ${CI:-} ]] || slot=()
MAJIK_UPDATE_CATALOG=1 "${slot[@]}" dotnet test Majik.Core.Api.Tests --no-build \
    --filter "FullyQualifiedName~AbilityCatalogGuardTests.TheCatalog_IsCurrent" --nologo -v q

summary=Majik.Core/CardData/Catalog/summary.tsv
echo
echo "Ability catalog (done / total)"
awk -F'\t' 'NR > 1 { printf "  %-40s %7d / %-7d", $1, $2, $3; if ($1 ~ /^families/) print ""; else printf " %5.1f%%\n", ($3 ? 100 * $2 / $3 : 0) }' "$summary"

if [[ -n $history ]]; then
    # Every metric of the summary, in its order: the history can't drift from the summary.
    header="date	commit$(awk -F'\t' 'NR > 1 { printf "\t%s done\t%s total", $1, $1 }' "$summary")"
    if [[ ! -s $history ]]; then
        printf '%s\n' "$header" >"$history"
    elif [[ $(head -n 1 "$history") != "$header" ]]; then
        echo "error: $history has other columns than the summary; start a new history file" >&2
        exit 1
    fi
    line="$(date -u +%F)	$(git rev-parse --short=9 HEAD)$(awk -F'\t' 'NR > 1 { printf "\t%s\t%s", $2, $3 }' "$summary")"
    printf '%s\n' "$line" >>"$history"
    echo "appended to $history"
fi
