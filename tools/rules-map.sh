#!/usr/bin/env bash
# #5370 — regenerate the Comprehensive Rules map (Majik.Core.Api.Tests/RulesMap/rules-map.tsv) from the
# rule citations of the code and the hand-kept rule-owners.tsv, and print the totals by section.
#
#   tools/rules-map.sh [--inventory FILE]
#
# --inventory FILE also writes how many rules each kind of file cites, and the numbers cited that are no
# rule of the list. The table needs no rules text; only extract-rule-numbers.py reads it.
set -euo pipefail

root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
inventory=
while (($#)); do
    case $1 in
        --inventory) inventory=${2:?--inventory needs a file}; shift 2 ;;
        *) echo "usage: tools/rules-map.sh [--inventory FILE]" >&2; exit 2 ;;
    esac
done

cd "$root"
dotnet build Majik.Core.Api.Tests --nologo -v q -clp:ErrorsOnly
# On a developer PC the run takes a test slot; the scheduled workflow (CI) has a machine of its own.
slot=(tools/test-slot.sh --)
[[ -z ${CI:-} ]] || slot=()
MAJIK_UPDATE_RULES_MAP=1 MAJIK_RULES_MAP_INVENTORY=$inventory "${slot[@]}" dotnet test Majik.Core.Api.Tests --no-build \
    --filter "FullyQualifiedName~RulesMapGuardTests.TheMap_IsCurrent" --nologo -v q

table=Majik.Core.Api.Tests/RulesMap/rules-map.tsv
echo
echo "Comprehensive Rules map: rules by status for each section (1 to 9 of the rules, by hundreds)"
awk -F'\t' '
    NR == 1 { next }
    { s = substr($1, 1, 1); st[$2] = 1; n[s, $2]++; t[s]++; all[$2]++; total++ }
    END {
        order = "not started|cited elsewhere|tested only|implemented|proved in a game"
        k = split(order, cols, "|")
        printf "%-8s", "section"; for (i = 1; i <= k; i++) printf " %17s", cols[i]; printf " %7s\n", "rules"
        for (s = 1; s <= 9; s++) {
            printf "%-8s", s "xx"; for (i = 1; i <= k; i++) printf " %17d", n[s, cols[i]]; printf " %7d\n", t[s]
        }
        printf "%-8s", "all"; for (i = 1; i <= k; i++) printf " %17d", all[cols[i]]; printf " %7d\n", total
    }' "$table"
