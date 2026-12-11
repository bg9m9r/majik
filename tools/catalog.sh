#!/usr/bin/env bash
# #5343, #5381 — regenerate the ability catalog (Majik.Core/CardData/Catalog/rows.tsv, families.tsv,
# nodes.tsv (#5375), next.tsv, summary.tsv) from the pool, the done records and the family readers, and print the summary.
#
#   tools/catalog.sh [--history FILE]
#   tools/catalog.sh --inventory <row id | node id>...
#   tools/catalog.sh --demand FILE [--decks FILE | --top N] [--pilot REV] [--no-build]
#
# The demand report writes Markdown to stdout. Use a local UTF-8 TSV of Commander-legal
# cards (rank, name, optional type; optional header), or fetch one with
# python tools/fetch-catalog-demand.py FILE. The optional JSON deck file is an array
# of {name, code, date, commanders, cards}, with card names in the two arrays.
# The report uses distinct cards, excludes basic lands, and keeps inputs local.
# --top selects the popularity cohort for node planning (default 1000).
# --pilot reads the frozen L11 comparison from a local Git revision of PR #5460.
# Fetch it with git fetch origin refs/pull/5460/head and pass --pilot FETCH_HEAD.
#
# --history FILE appends one line to FILE (date, commit, every figure of the summary and the throughput); the file
# is created with its header row. The scheduled workflow (.github/workflows/catalog-history.yml)
# keeps the history on the `metrics` branch; nothing is appended per merge.
#
# --inventory prints, for each row id (rows.tsv) or node id (nodes.tsv), every card that prints it, the distinct printed
# values, the other lines and sections of each card, its record status and how it is built today (line-shape proof design
# 9.3 and 10.2). It writes nothing to the catalog.
set -euo pipefail

root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
history=
inventory=()
demand=
decks=
top=
pilot=
build=1
usage() {
    echo "usage: tools/catalog.sh [--history FILE] | --inventory <id>... | --demand FILE [--decks FILE | --top N] [--pilot REV] [--no-build]" >&2
    exit 2
}

input_path() {
    if command -v cygpath >/dev/null; then
        cygpath -aw "$1"
    else
        local directory
        directory=$(cd -- "$(dirname -- "$1")" && pwd) || return
        echo "$directory/$(basename -- "$1")"
    fi
}
while (($#)); do
    case $1 in
        --history) history=${2:?--history needs a file}; shift 2 ;;
        --inventory) shift; (($#)) || { echo "usage: tools/catalog.sh --inventory <id>..." >&2; exit 2; }
            while (($#)); do inventory+=("$1"); shift; done ;;
        --demand) demand=$(input_path "${2:?--demand needs a file}"); shift 2 ;;
        --decks) decks=$(input_path "${2:?--decks needs a file}"); shift 2 ;;
        --top) top=$2; shift 2 ;;
        --pilot) pilot=$2; shift 2 ;;
        --no-build) build=; shift ;;
        *) usage ;;
    esac
done

[[ ( -z $decks && -z $top && -z $pilot && -n $build ) || -n $demand ]] || usage
[[ -z $top || ( -z $decks && $top =~ ^[1-9][0-9]*$ ) ]] || usage
[[ -z $demand || ( -z $history && ${#inventory[@]} == 0 ) ]] || usage

cd "$root"
if [[ -n $demand ]]; then
    [[ -z $build ]] || dotnet build Majik.Core.Api.Tests --nologo -v q -clp:ErrorsOnly >&2
    tmp=$(mktemp -d)
    trap 'rm -f "$tmp/report.md" "$tmp/part1-lines.tsv" "$tmp/unread.tsv"; rmdir "$tmp"' EXIT
    pilot_dir=
    pilot_revision=
    if [[ -n $pilot ]]; then
        pilot_revision=$(git rev-parse --verify --end-of-options "$pilot^{commit}")
        for file in part1-lines.tsv unread.tsv; do
            git show "$pilot_revision:Majik.Core.Api.Tests/NodePilot/$file" > "$tmp/$file"
        done
        pilot_dir=$(input_path "$tmp")
    fi
    MAJIK_CATALOG_DEMAND="$demand" MAJIK_CATALOG_DECKS="$decks" MAJIK_CATALOG_DEMAND_OUT="$(input_path "$tmp/report.md")" \
        MAJIK_CATALOG_PILOT_DIR="$pilot_dir" MAJIK_CATALOG_PILOT_REV="$pilot_revision" MAJIK_CATALOG_PLAN_TOP="${top:-1000}" \
        tools/test-slot.sh -- dotnet test Majik.Core.Api.Tests --no-build --blame-hang-timeout 5m \
        --filter 'FullyQualifiedName=Majik.Core.Api.Tests.Catalog.CatalogDemandTests.Report_IsWrittenWhenAsked' --nologo -v q >&2
    cat "$tmp/report.md"
    exit 0
fi

# The catalog reads the records embedded in Majik.Core: build first.
dotnet build Majik.Core.Api.Tests --nologo -v q -clp:ErrorsOnly
# On a developer PC the run takes a test slot; the scheduled workflow (CI) has a machine of its own.
slot=(tools/test-slot.sh --)
[[ -z ${CI:-} ]] || slot=()

if ((${#inventory[@]})); then
    out=$(mktemp)
    trap 'rm -f "$out"' EXIT
    # dotnet is a Windows program under Git Bash: give it a path it can write.
    out_arg=$out
    command -v cygpath >/dev/null && out_arg=$(cygpath -w "$out")
    MAJIK_CATALOG_INVENTORY="${inventory[*]}" MAJIK_CATALOG_INVENTORY_OUT="$out_arg" "${slot[@]}" dotnet test Majik.Core.Api.Tests --no-build \
        --filter "FullyQualifiedName~AbilityCatalogGuardTests.Inventory_IsWrittenWhenAsked" --nologo -v q >&2
    cat "$out"
    exit 0
fi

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
    today=$(date -u +%F)
    commit=$(git rev-parse --short=9 HEAD)
    # The history is a table by column name: a column the summary has and the history has not is added at the end (older lines get
    # empty cells), a column the summary no longer has stays (new lines leave it empty), and a metric renamed in the summary is
    # carried over by the rename list, so that no figure ever moves to another column or is lost.
    # The throughput (9.4) is not in the summary, which only repeats what the repository holds: it is the change in the figures
    # of the history itself, over the last 7 and 30 days.
    tmp=$(mktemp)
    trap 'rm -f "$tmp"' EXIT
    awk -F'\t' -v OFS='\t' -v today="$today" -v commit="$commit" -v hist="$history" '
        function days(d,   y, m, dd, era, yoe, doy, doe) {      # days since 1970-01-01 of an ISO date
            split(d, p, "-"); y = p[1] + 0; m = p[2] + 0; dd = p[3] + 0
            if (m <= 2) y--
            era = int(y / 400); yoe = y - era * 400
            doy = int((153 * (m + (m > 2 ? -3 : 9)) + 2) / 5) + dd - 1
            doe = yoe * 365 + int(yoe / 4) - int(yoe / 100) + doy
            return era * 146097 + doe - 719468
        }
        function renamed(n) { return (n in rename) ? rename[n] : n }
        function add(n) { if (!(n in col)) { col[n] = ++ncol; name[ncol] = n } }
        BEGIN {
            rename["cards done"] = "cards playable done"; rename["cards total"] = "cards playable total"
            add("date"); add("commit")
            while ((getline line < hist) > 0) {
                if (++hl == 1) { n = split(line, hc, "\t"); for (i = 1; i <= n; i++) add(renamed(hc[i])); continue }
                rows[++nrows] = line
            }
            close(hist)
        }
        FNR == 1 && FILENAME == ARGV[1] { next }
        { add($1 " done"); add($1 " total"); val[$1 " done"] = $2; val[$1 " total"] = $3 }
        END {
            # the throughput columns follow the summary ones, in a fixed order
            split("cards playable|families proved", tp, "|")
            split("7 30", span, " ")
            for (t = 1; t <= 2; t++) for (s = 1; s <= 2; s++) add("throughput: " tp[t] " in " span[s] " days")
            cur["cards playable"] = val["cards playable done"]
            cur["families proved"] = val["families proved / cited (not progress) done"]
            histcol["cards playable"] = col["cards playable done"]
            histcol["families proved"] = col["families proved / cited (not progress) done"]
            val["date"] = today; val["commit"] = commit
            # old lines, by the header they were written with
            for (r = 1; r <= nrows; r++) {
                n = split(rows[r], f, "\t")
                for (i = 1; i <= n; i++) old[r, renamed(hc[i])] = f[i]
            }
            for (t = 1; t <= 2; t++) for (s = 1; s <= 2; s++) {
                best = ""
                for (r = 1; r <= nrows; r++) {
                    d = old[r, "date"]; v = old[r, name[histcol[tp[t]]]]
                    if (d != "" && v != "" && days(today) - days(d) >= span[s] && (best == "" || d > bestdate)) { best = v; bestdate = d }
                }
                val["throughput: " tp[t] " in " span[s] " days"] = (best == "" ? "" : cur[tp[t]] - best)
            }
            line = ""
            for (c = 1; c <= ncol; c++) line = line (c > 1 ? OFS : "") name[c]
            print line
            for (r = 1; r <= nrows; r++) {
                line = ""
                for (c = 1; c <= ncol; c++) line = line (c > 1 ? OFS : "") old[r, name[c]]
                print line
            }
            line = ""
            for (c = 1; c <= ncol; c++) line = line (c > 1 ? OFS : "") val[name[c]]
            print line
        }' "$summary" >"$tmp"
    mv "$tmp" "$history"
    trap - EXIT
    echo "appended to $history"
    awk -F'\t' 'NR == 1 { for (i = 1; i <= NF; i++) if ($i ~ /^throughput/) c[i] = $i; next } { last = $0 } END { n = split(last, f, "\t"); for (i in c) printf "  %-58s %s\n", c[i], (f[i] == "" ? "n/a (history is shorter)" : f[i]) }' "$history" | sort
fi
