#!/usr/bin/env bash
# #5343 — regenerate the ability catalog (Majik.Core/CardData/Catalog/rows.tsv, families.tsv,
# nodes.tsv (#5375), summary.tsv) from the pool, the done records and the family readers, and print the summary.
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
awk -F'\t' 'NR > 1 { printf "  %-62s %7d / %-7d", $1, $2, $3; if ($1 ~ /^families/) print ""; else printf " %5.1f%%\n", ($3 ? 100 * $2 / $3 : 0) }' "$summary"

# The gate of owner decision D0 (#5375): cards wholly covered by node readings on 3 or more cards must be at
# least 1.5 times those covered by rows on 3 or more cards, or D0 goes back to the owner and L11 does not start.
awk -F'\t' '
    $1 == "cards wholly covered by rows on 3 or more cards" { rows = $2 }
    $1 == "cards wholly covered by node readings on 3 or more cards" { nodes = $2 }
    END {
        if (!rows) exit
        ratio = nodes / rows
        printf "\nD0 gate: node coverage at 3+ cards is %.2f times row coverage (%d / %d): %s\n", ratio, nodes, rows,
            (ratio >= 1.5 ? "PASS (at least 1.5)" : "FAIL (under 1.5; D0 goes back to the owner, L11 does not start)")
    }' "$summary"

if [[ -n $history ]]; then
    # Every metric of the summary, in its order: the history can't drift from the summary.
    header="date	commit$(awk -F'\t' 'NR > 1 { printf "\t%s done\t%s total", $1, $1 }' "$summary")"
    if [[ ! -s $history ]]; then
        printf '%s\n' "$header" >"$history"
    elif [[ $(head -n 1 "$history") != "$header" ]]; then
        old=$(head -n 1 "$history")
        # A metric added to the summary extends the history: the older lines get empty cells for it.
        # Any other change of columns is refused.
        if [[ $header == "$old"$'\t'* ]]; then
            cols_old=$(awk -F'\t' '{ print NF }' <<<"$old")
            cols_new=$(awk -F'\t' '{ print NF }' <<<"$header")
            pad=$(printf '\t%.0s' $(seq 1 $((cols_new - cols_old))))
            { printf '%s\n' "$header"; tail -n +2 "$history" | sed "s/\$/$pad/"; } >"$history.new"
            mv "$history.new" "$history"
        else
            echo "error: $history has other columns than the summary; start a new history file" >&2
            exit 1
        fi
    fi
    line="$(date -u +%F)	$(git rev-parse --short=9 HEAD)$(awk -F'\t' 'NR > 1 { printf "\t%s\t%s", $2, $3 }' "$summary")"
    printf '%s\n' "$line" >>"$history"
    echo "appended to $history"
fi
