#!/usr/bin/env bash
# Tests of tools/pr-refresh.sh (#4925): a throwaway repository with a local
# "origin", and stand-ins for gh and dotnet. No network, no build; under a minute
# on Linux, a few on Windows.
#   tools/pr-refresh.tests.sh
set -uo pipefail

here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
T=$(mktemp -d "${TMPDIR:-/tmp}/pr-refresh-tests.XXXXXX")
trap 'rm -rf "$T"' EXIT
export TMPDIR=$T/tmp GIT_CONFIG_GLOBAL=/dev/null GIT_CONFIG_NOSYSTEM=1
export GIT_AUTHOR_NAME=Tester GIT_AUTHOR_EMAIL=tester@example.invalid
export GIT_COMMITTER_NAME=Tester GIT_COMMITTER_EMAIL=tester@example.invalid
mkdir -p "$TMPDIR" "$T/bin" "$T/gh"

failures=0
check() { # check <what> <command...>
    local what=$1
    shift
    if "$@" >/dev/null 2>&1; then echo "ok   $what"; else echo "FAIL $what"; failures=$((failures + 1)); fi
}

# ---- the script keeps up with the repository -----------------------------------

python3_or_python() { "$(command -v python || command -v python3)" "$@"; }

repo=$(cd "$here/.." && pwd)
# What in a tree is a generated table, or switches one on, and is not in the
# list (#5085). Prints each; non-zero when there is one.
unlisted() ( # unlisted <tree>
    source "$here/pr-refresh.sh"
    load_tables "$repo/scripts" || { echo "$TABLES_PROBLEM" >&2; exit 1; }
    cd "$1" || exit 2
    status=0
    while IFS= read -r path; do
        [[ $path != scripts/generated-tables.tsv ]] || continue
        classify_path "$path"
        [[ $KIND != source ]] || { echo "unlisted table $path"; status=1; }
    done < <(git ls-files -- '*.tsv')
    switches=$(table_rows | cut -d'|' -f5)
    while IFS= read -r switch; do
        [[ -z $switch ]] || grep -qxF "$switch" <<<"$switches" || { echo "unlisted switch $switch"; status=1; }
    done < <(git grep -hoE 'MAJIK_(UPDATE|REGEN)_[A-Z0-9]+(_[A-Z0-9]+)*' -- '*.cs' '*.py' '*.sh' ':!tools/pr-refresh.tests.sh' | sort -u)
    exit $status
)
# Every generator names tests, a switch and files that exist: a renamed or moved
# one would only show up in the middle of a refresh.
generators_exist() (
    source "$here/pr-refresh.sh"
    cd "$repo" || exit 1
    load_tables "$repo/scripts" || { echo "$TABLES_PROBLEM" >&2; exit 1; }
    status=0
    while IFS='|' read -r name path key judge switch project write checks also stage end; do
        [[ $stage == [12] ]] || { echo "$name: stage \"$stage\" is not 1 or 2" >&2; status=1; }
        # The eleven columns, read in place (the vocabulary of "end" is the guard test's, GeneratedTablesTests).
        [[ -n $end && $end != *"|"* ]] || { echo "$name: not eleven columns (end state \"$end\")" >&2; status=1; }
        [[ $judge == old || -n $(git ls-files -- ":(glob)$path") ]] || { echo "$name: nothing at $path" >&2; status=1; }
        [[ $also == - || -n $(git ls-files -- "$also") ]] || { echo "$name: nothing at $also" >&2; status=1; }
        if [[ $switch == MAJIK_* ]]; then
            git grep -q "$switch" -- '*.cs' || { echo "$name: no switch $switch" >&2; status=1; }
        fi
        [[ $project != - ]] || continue
        for one in ${write//,/ } ${checks//,/ }; do
            [[ $one != - ]] || continue
            file=$(git grep -lE "class ${one%%.*}\b" -- "$project" | head -1)
            [[ -n $file ]] && { [[ $one != *.* ]] || grep -q " ${one#*.}" "$file"; } ||
                { echo "$name: no test $one in $project" >&2; status=1; }
        done
    done < <(table_rows)
    exit $status
)
# Every required check names the workflow file that reports it, and that file has
# the job: a moved one would hide a broken workflow.
required_checks_exist() (
    source "$here/pr-refresh.sh"
    cd "$repo" || exit 1
    ((${#REQUIRED_CHECKS[@]} == 2)) || exit 1
    for required in "${REQUIRED_CHECKS[@]}"; do
        grep -qE "^  ${required%%:*}:" "${required#*:}" || { echo "no job ${required%%:*} in ${required#*:}" >&2; exit 1; }
    done
)
# The folder snapshots (#4898) are no *.tsv files, so they are asked for by name:
# each path, the old single files too, and a generator that a refresh runs.
snapshots_listed() ( # snapshots_listed <folder of the list>
    source "$here/pr-refresh.sh"
    load_tables "$1" || { echo "$TABLES_PROBLEM" >&2; exit 1; }
    status=0
    while read -r name path; do
        [[ $(kind_of "$path") == "$name" ]] || { echo "$path is not $name"; status=1; }
        all_generators | grep -qx "$name" || { echo "no generator $name"; status=1; }
    done <<'PATHS'
parity Majik.Core.Tests/CardData/Definitions/golden/a-card.json
parity Majik.Core.Tests/CardData/Definitions/golden/json-carddef-parity.txt
openapi Majik.Server.Tests/Snapshots/openapi/schemas/A.json
openapi Majik.Server.Tests/Snapshots/openapi.v1.json
PATHS
    exit $status
)
check "the parity and OpenAPI generators are listed" snapshots_listed "$repo/scripts"
for dropped in parity openapi; do
    mkdir -p "$T/no-$dropped"
    grep -v "^$dropped	" "$repo/scripts/generated-tables.tsv" >"$T/no-$dropped/generated-tables.tsv"
    found=$(snapshots_listed "$T/no-$dropped"); code=$?
    check "and that check fails without $dropped" test "$code" == 1
    check "naming it" grep -qx "no generator $dropped" <<<"$found"
done
check "every required check names a workflow file that has its job" required_checks_exist
check "every generated table and switch is in the list" unlisted "$repo"
check "the list, .gitattributes and the row merge agree" python3_or_python "$repo/scripts/merge-rows.py" --self-test
check "every generator names tests, a switch and files that exist" generators_exist

legacy_registry() (
    source "$here/pr-refresh.sh"
    mkdir -p "$T/legacy"
    awk -F '\t' '!/^#/ {sub(/\t[^\t]*$/, ""); print}' "$repo/scripts/generated-tables.tsv" >"$T/legacy/generated-tables.tsv"
    load_tables "$T/legacy" && [[ $(writers_at 1 ' records ') == records ]]
)
check "an unversioned registry can omit the end column" legacy_registry

bad_registry() ( # bad_registry <message pattern> <registry contents>
    source "$here/pr-refresh.sh"
    mkdir -p "$T/malformed"
    printf '%s\n' "$2" >"$T/malformed/generated-tables.tsv"
    # The first argument supplies the diagnostic pattern.
    # shellcheck disable=SC2053
    ! load_tables "$T/malformed" && [[ $TABLES_PROBLEM == $1 ]]
)
registry_row=$(grep $'^records\t' "$repo/scripts/generated-tables.tsv")
format_one=$'# format: 1\n'
check "format 1 requires the end column" bad_registry '*unsupported column count*records*' "$format_one${registry_row%$'\t'*}"
check "a pipe within a field is rejected" bad_registry '*malformed row*records*' "$format_one${registry_row/Records/Records|extra}"
check "an empty field is rejected" bad_registry '*malformed row*records*' "$format_one${registry_row/MAJIK_UPDATE_CARD_RECORDS/}"
check "a generator name containing whitespace is rejected" bad_registry '*invalid generator name*records*' "$format_one $registry_row"
check "an invalid stage is rejected" bad_registry '*invalid stage*records*' "$format_one${registry_row%$'\t1\t'*}"$'\t9\tpermanent'
check "a repeated version line is rejected" bad_registry '*duplicate format line*' "$format_one$format_one$registry_row"
check "a registry without any rows is rejected" bad_registry '*no rows*' "$format_one"

# ---- stand-ins ----------------------------------------------------------------

cat >"$T/bin/dotnet" <<'EOF'
#!/usr/bin/env bash
# FAKE_DOTNET: fail | nomatch | checkfail (the run with no switch fails) | (a
# generator writes what $FAKE_GH/drift/<switch>/ holds, as the real test would,
# and a run with no switch fails until the tree holds it, as the guard would)
[[ $1 == test ]] || exit 0
switches=$(compgen -e | grep -E '^MAJIK_(UPDATE|REGEN)_' | sort | tr '\n' ' ')
echo "${switches:-check }$*" >>"$FAKE_GH/dotnet-calls"
case ${FAKE_DOTNET:-} in
    fail) echo "  Failed A.GeneratorTests.Writes [1 ms]"; echo "Failed!  - Failed:     1, Passed:     0"; exit 1 ;;
    nomatch) echo "No test matches the given testcase filter"; exit 0 ;;
    checkfail) [[ -n $switches ]] || { echo "  Failed A.ThreeSeatTableTests.TheUnprovedCount_OnlyFalls [1 ms]"; echo "Failed!  - Failed:     1, Passed:     3"; exit 1; } ;;
esac
if [[ -z $switches && -d $FAKE_GH/drift ]]; then
    while IFS= read -r file; do
        diff -q --strip-trailing-cr "$FAKE_GH/drift/$file" "${file#*/}" >/dev/null 2>&1 ||
            { echo "  Failed A.ZoneFunnelScanTests.IsStale [1 ms]"; echo "Failed!  - Failed:     1, Passed:     3"; exit 1; }
    done < <(cd "$FAKE_GH/drift" && find . -type f | sed 's|^\./||')
fi
for switch in $switches; do
    [[ ! -d $FAKE_GH/drift/$switch ]] || cp -r "$FAKE_GH/drift/$switch/." .
done
echo "Passed!  - Failed:     0, Passed:     1, Skipped:     0, Total:     1"
EOF

cat >"$T/bin/gh" <<'EOF'
#!/usr/bin/env bash
# Answers from the files in $FAKE_GH (already in the shape the -q filter gives).
answer() { [[ ! -f $FAKE_GH/$1 ]] || cat "$FAKE_GH/$1"; }
[[ $2 != --allow-escape-sequences ]] || set -- "$1" "${@:3}"
case "$1 $2" in
    "api graphql")
        # The enqueue check reads auto-merge back (query autoMergeCheck) and may run the
        # mutation. $FAKE_GH/automerge: "never" (it stays unset), "mutation" (set once the
        # mutation ran), else set at once.
        case "$*" in
            *enablePullRequestAutoMerge*) echo "mutation $*" >>"$FAKE_GH/calls"; : >"$FAKE_GH/mutated" ;;
            *autoMergeCheck*)
                case $(cat "$FAKE_GH/automerge" 2>/dev/null) in
                    never) printf 'PR_node\tunset\n' ;;
                    mutation) [[ -f $FAKE_GH/mutated ]] && printf 'PR_node\tset\n' || printf 'PR_node\tunset\n' ;;
                    *) printf 'PR_node\tset\n' ;;
                esac ;;
            *) answer pr ;;
        esac ;;
    "api "*"runs?head_sha="*) answer head-runs ;;
    "api "*"runs?event=merge_group"*) answer queue-run ;;
    "api "*"/check-runs?"*) answer check-runs ;;
    "api "*"/jobs?per_page=1") cat "$FAKE_GH/job-count" ;;  # no file: the read fails
    "api "*"/jobs?"*) answer jobs ;;
    "api "*"/logs") answer log ;;
    "pr merge" | "run rerun") echo "$*" >>"$FAKE_GH/calls" ;;
    *) echo "unexpected: gh $*" >&2; exit 1 ;;
esac
EOF
chmod +x "$T/bin/dotnet" "$T/bin/gh"
export PATH="$T/bin:$PATH" FAKE_GH=$T/gh REFRESH_SLEEP=true

# ---- the repository -----------------------------------------------------------

git init -q --bare -b main "$T/origin.git"
git clone -q "$T/origin.git" "$T/clone" 2>/dev/null
cd "$T/clone" || exit 1
git switch -q -c main 2>/dev/null
mkdir -p tools scripts Majik.Core/CardData/Records Majik.TestSupport
cp "$here/pr-refresh.sh" tools/
# The real list may be empty: the copy under test gets a sample entry.
sed -i '/^FLAKY_TESTS=($/a SampleTests.FailsNowAndThen' tools/pr-refresh.sh
cp "$here/../scripts/merge-rows.py" "$here/../scripts/generated-tables.tsv" scripts/
# The baseline script builds the solution: here it says it was called, and when
# $FAKE_GH/uses says what the build would report, the real one runs on that.
cp "$here/../scripts/banned-api-baseline.py" scripts/banned_real.py
cat >scripts/banned-api-baseline.py <<'EOF'
import os, sys
fake = os.environ["FAKE_GH"]
open(os.path.join(fake, "banned-calls"), "a").write("update\n")
uses = os.path.join(fake, "uses")
if os.path.exists(uses):
    sys.dont_write_bytecode = True
    import banned_real as real
    real.PROJECTS = ["Majik.Core"]
    real.subprocess.run = lambda *a, **k: None
    real.reported = lambda project: {(s, f): int(n) for s, f, n in real.rows(uses)}
    real.update(False)
EOF
mkdir -p Majik.Core && : >Majik.Core/BannedApiFunnels.tsv
mkdir -p Majik.Core.Tests/Zones Majik.Core.Tests/Multiplayer Majik.Core.Api.Tests/DeckCoverage
printf '# kind\tfile\tcount\nadd\tA.cs\t2\nadd\tB.cs\t1\n' >Majik.Core.Tests/Zones/zone-funnel-sites.tsv
printf 'deck\tlist\tcard\tcopies\tstatus\tdetail\nBurn\tmain\tBolt\t4\tworks\t\n' >Majik.Core.Api.Tests/DeckCoverage/deck-coverage.tsv
echo '["Card|1"] = 1,' >Majik.Core.Tests/Multiplayer/UnprovedThreeSeatLines.cs
printf '#!/usr/bin/env bash\nshift\nexec "$@"\n' >tools/test-slot.sh
chmod +x tools/*.sh
printf 'line\t1\tbase\n' >Majik.Core/CardData/Records/a-card.tsv
printf '# ratchet\tkey\tfrom\tto\twhy\n' >Majik.TestSupport/ratchet-growth.tsv
echo 'class Source { int a = 1; }' >Majik.Core/Source.cs
mkdir -p Majik.Server.Tests/Snapshots && echo base >Majik.Server.Tests/Snapshots/openapi.v1.json
printf '# symbol	file	count
S	a.cs	5
S	b.cs	4
S	c.cs	3
' >Majik.Core/BannedApiBaseline.tsv
printf '*/BannedApiBaseline.tsv merge=majik-rows
Majik.TestSupport/ratchet-growth.tsv merge=majik-rows
' >.gitattributes
git add -A
git update-index --chmod=+x tools/test-slot.sh tools/pr-refresh.sh
git commit -qm base
git push -q origin main

branch() { # branch <name> <command>: a pull request branch off the base
    git switch -q -c "$1" main && eval "$2" && git add -A && git commit -qm "$1" && git push -q origin "$1"
    git switch -q main
}
record() { printf 'line\t1\t%s\n' "$1" >Majik.Core/CardData/Records/a-card.tsv; }
growth() { printf 'r\t%s\t0\t1\twhy\n' "$1" >>Majik.TestSupport/ratchet-growth.tsv; }
branch pr-clean 'echo x >clean.txt'
branch pr-old-snapshot 'echo theirs >Majik.Server.Tests/Snapshots/openapi.v1.json'
branch pr-generated 'record theirs-pr'
branch pr-rows 'growth b'
branch pr-source 'record theirs-pr; echo "class Source { int a = 2; }" >Majik.Core/Source.cs'
branch pr-fail 'record theirs-pr'
branch pr-nomatch 'record theirs-pr'
branch pr-no-writer 'sed -i "/^records\t/s/CardRecordGuardTests\.EveryCardWithADefinition_HasItsRecord_AndTheRecordIsCurrent/-/" scripts/generated-tables.tsv'
branch pr-new-format 'sed -i "s/^# format: .*/# format: 99/" scripts/generated-tables.tsv'
branch pr-extra-column 'sed -i "/^records\t/s/\$/\textra/" scripts/generated-tables.tsv'
branch pr-no-registry 'git rm -q scripts/generated-tables.tsv'
branch pr-dry 'record theirs-pr'
branch pr-auto 'echo y >auto.txt'
branch pr-broken 'echo z >broken.txt'
branch pr-docs 'mkdir docs && echo notes >docs/notes.md'
for name in drift raise worse checkfail current none opt-out; do branch "pr-$name" "echo $name >$name.txt"; done

record from-main
growth a
echo 'class Source { int a = 3; }' >Majik.Core/Source.cs
git rm -q Majik.Server.Tests/Snapshots/openapi.v1.json
mkdir -p Majik.Server.Tests/Snapshots/openapi && echo main >Majik.Server.Tests/Snapshots/openapi/document.json
git add -A Majik.Server.Tests
git commit -qam 'main moves' && git push -q origin main
main_before=$(git rev-parse main)

# ---- checks --------------------------------------------------------------------

run() { OUT=$(tools/pr-refresh.sh "$@" 2>"$T/stderr"); CODE=$?; echo "     > $OUT"; }
line() { [[ $OUT == $1 ]]; }
tip() { git -C "$T/origin.git" rev-parse "$1"; }
file() { git -C "$T/origin.git" show "$1:$2"; }
untouched() { [[ $(tip "$1") == "$(git rev-parse "$1")" ]]; }
merged() { git -C "$T/origin.git" merge-base --is-ancestor "$main_before" "$1"; }
no_leftovers() { [[ $(git worktree list | wc -l) == 1 && -z $(git for-each-ref refs/pr-refresh) && -z $(ls "$TMPDIR" | grep -v logs) ]]; }

run --branch pr-clean
check "a clean merge is pushed" line "REFRESHED pr-clean*"
check "it holds main" merged pr-clean

# drift <switch> <path> <printf text>: what that generator writes from now on
drift() { mkdir -p "$FAKE_GH/drift/$1/$(dirname "$2")"; printf "$3" >"$FAKE_GH/drift/$1/$2"; }
no_drift() { rm -rf "$FAKE_GH/drift" "$FAKE_GH/dotnet-calls" "$FAKE_GH/banned-calls"; }
ZONES=Majik.Core.Tests/Zones/zone-funnel-sites.tsv
COVERAGE=Majik.Core.Api.Tests/DeckCoverage/deck-coverage.tsv
SEATS=Majik.Core.Tests/Multiplayer/UnprovedThreeSeatLines.cs
listed_switches() { awk -F'\t' '!/^#/ && $4 != "manual" && $5 ~ /^MAJIK_/ {print $5}' scripts/generated-tables.tsv | sort -u; }
ran_switches() { grep -ohE 'MAJIK_(UPDATE|REGEN)_[A-Z_]+' "$FAKE_GH/dotnet-calls" | sort -u; }

no_drift
drift MAJIK_UPDATE_ZONE_FUNNEL_SITES $ZONES '# kind\tfile\tcount\r\nadd\tA.cs\t1\r\n'
drift MAJIK_UPDATE_THREE_SEAT_TABLE $SEATS ''
run --branch pr-drift
check "a table that drifted with no conflict is regenerated" line "REGENERATED pr-drift*"
check "and the line says which files" line "*zone-funnel-sites.tsv*"
check "the stale entry is gone from the pushed table" test "$(file pr-drift $ZONES | grep -c B.cs)" == 0
check "the pruned listing is pushed too" test -z "$(file pr-drift $SEATS)"
check "the commit names the files" grep -q "$ZONES" <<<"$(git -C "$T/origin.git" log -1 --format=%B pr-drift)"
check "every switch in the list was run" test "$(ran_switches)" == "$(listed_switches)"
check "the banned-API baseline was lowered" test -f "$FAKE_GH/banned-calls"
check "the guards ran again with no switch" grep -q '^check .*LayerShadowTests' "$FAKE_GH/dotnet-calls"

no_drift
drift MAJIK_UPDATE_ZONE_FUNNEL_SITES $ZONES '# kind\tfile\tcount\nadd\tA.cs\t3\nadd\tB.cs\t1\n'
run --branch pr-raise
check "a count that rose needs an agent" line "NEEDS-AGENT pr-raise *regression*A.cs*diff:*"
check "the branch is untouched" untouched pr-raise
check "the diff is there to read" grep -q '+add.A.cs.3' "$(sed -nE 's/.*diff: ([^ );]+).*/\1/p' <<<"$OUT")"

no_drift
drift MAJIK_UPDATE_DECK_COVERAGE $COVERAGE 'deck\tlist\tcard\tcopies\tstatus\tdetail\nBurn\tmain\tBolt\t4\tcannot be cast\t\n'
run --branch pr-worse
check "a card that got worse needs an agent" line "NEEDS-AGENT pr-worse *regression*Bolt*"
check "the branch is untouched" untouched pr-worse

no_drift
FAKE_DOTNET=checkfail run --branch pr-checkfail
check "a guard that fails after regeneration needs an agent" line "NEEDS-AGENT pr-checkfail *TheUnprovedCount_OnlyFalls*"
check "the branch is untouched" untouched pr-checkfail

no_drift
run --branch pr-none
check "nothing drifted: a plain refresh" line "REFRESHED pr-none*"
check "the guards were asked" grep -q '^check .*LayerShadowTests' "$FAKE_GH/dotnet-calls"
check "and no generator ran" test -z "$(ran_switches)"

no_drift
run --branch pr-docs
check "a branch of documents only is merged" line "REFRESHED pr-docs*"
check "with nothing built or tested" test ! -f "$FAKE_GH/dotnet-calls" -a ! -f "$FAKE_GH/banned-calls"

no_drift
run --no-regenerate --branch pr-opt-out
check "--no-regenerate only merges" line "REFRESHED pr-opt-out*"
check "and runs no generator" test ! -f "$FAKE_GH/dotnet-calls"

no_drift
run --branch pr-current
drift MAJIK_UPDATE_ZONE_FUNNEL_SITES $ZONES '# kind\tfile\tcount\nadd\tA.cs\t1\n'
run --branch pr-current
check "an up to date branch is left alone" line "SKIPPED pr-current (up to date with main)"
run --regenerate --branch pr-current
check "--regenerate rewrites an up to date branch" line "REGENERATED pr-current*"
check "in a signed commit" grep -q 'Signed-off-by: Tester' <<<"$(git -C "$T/origin.git" log -1 --format=%B pr-current)"

no_drift
drift MAJIK_UPDATE_CARD_RECORDS Majik.Core/CardData/Records/a-card.tsv 'line\t1\tregenerated\r\n'
run --branch pr-generated
check "a conflict in a generated file is regenerated" line "REGENERATED pr-generated*"
check "the pushed record is the regenerated one, with LF" \
    test "$(file pr-generated Majik.Core/CardData/Records/a-card.tsv | od -c)" == "$(printf 'line\t1\tregenerated\n' | od -c)"
check "the record generator ran" grep -q 'CardRecordGuardTests.EveryCardWithADefinition' "$FAKE_GH/dotnet-calls"
check "the merge commit is signed off" grep -q 'Signed-off-by: Tester' <<<"$(git -C "$T/origin.git" log -1 --format=%B pr-generated)"
check "it holds main" merged pr-generated

no_drift
run --branch pr-rows
check "rows of a hand-kept table are merged by row" line "REGENERATED pr-rows*"
check "both rows are there" test "$(file pr-rows Majik.TestSupport/ratchet-growth.tsv | grep -c '^r')" == 2

run --branch pr-source
check "a source conflict needs an agent" line "NEEDS-AGENT pr-source *Majik.Core/Source.cs*"
check "and lists every conflicted path" line "*Records/a-card.tsv*"
check "exit code 1" test "$CODE" == 1
check "the branch is untouched" untouched pr-source

FAKE_DOTNET=fail run --branch pr-fail
check "a failing generator needs an agent" line "NEEDS-AGENT pr-fail *regeneration failed*"
check "the branch is untouched" untouched pr-fail

FAKE_DOTNET=nomatch run --branch pr-nomatch
check "a generator filter that matches nothing is a failure" line "NEEDS-AGENT pr-nomatch *"
check "the branch is untouched" untouched pr-nomatch

no_drift
run --regenerate --branch pr-no-writer
check "a wanted generator with no writing row fails even when other generators match" test "$CODE" == 1
check "the failure names the registry, stage and missing generator" line "NEEDS-AGENT pr-no-writer *generated-tables.tsv*stage 1 (missing: records)*"
check "no table tests ran for a stage with a missing writer" test ! -f "$FAKE_GH/dotnet-calls"
check "the branch is untouched" untouched pr-no-writer

no_drift
run --regenerate --branch pr-new-format
check "a newer registry format fails the refresh" test "$CODE" == 1
check "the failure reports the format in the tree being refreshed" line "NEEDS-AGENT pr-new-format *generated-tables.tsv uses format 99*"
check "no table tests ran" test ! -f "$FAKE_GH/dotnet-calls"
check "the banned-API generator did not run" test ! -f "$FAKE_GH/banned-calls"
check "the branch is untouched" untouched pr-new-format

run --regenerate --branch pr-extra-column
check "a registry with an extra column fails the refresh" test "$CODE" == 1
check "the failure names the row with the wrong width" line "NEEDS-AGENT pr-extra-column *unsupported column count*records*"
check "the branch is untouched" untouched pr-extra-column

run --regenerate --branch pr-no-registry
check "a missing registry fails without falling back to the calling tree" test "$CODE" == 1
check "the failure names the missing registry" line "NEEDS-AGENT pr-no-registry *could not read scripts/generated-tables.tsv*"
check "the branch is untouched" untouched pr-no-registry

run --dry-run --branch pr-dry
check "a dry run says what it would do" line "REGENERATED pr-dry (dry run*"
check "and pushes nothing" untouched pr-dry

no_drift
run --branch main
check "main is never pushed to" line "SKIPPED main *"

# pr <state> <branch> <mergeable> <merge queue entry or -> <auto-merge> <last removal reason>
pr() {
    rm -f "$FAKE_GH"/{calls,head-runs,queue-run,jobs,log,check-runs,job-count,automerge,mutated}
    printf '%s\tfalse\tmain\t%s\t%s\t%s\t%s\t%s\t%s\n' "$1" "$2" "$(tip "$2")" "$3" "$4" "$5" "$6" >"$FAKE_GH/pr"
}
failed_run() { # failed_run <test name>...: the head's CI failed on these tests
    printf '111\tCI\tcompleted\tfailure\t1\t.github/workflows/ci.yml\n' >"$FAKE_GH/head-runs"
    printf 'build-test\ndco\n' >"$FAKE_GH/check-runs"
    printf '222\tapi-tests\tfailure\n333\tbuild-test\tfailure\n' >"$FAKE_GH/jobs"
    local name
    for name in "$@"; do printf '2026-01-01T00:00:00.0Z   Failed %s [3 s]\r\n' "$name"; done >"$FAKE_GH/log"
    printf '2026-01-01T00:00:00.0Z      Failed: %s\r\n' $# >>"$FAKE_GH/log"
}
FLAKY='Majik.Core.Tests.Sample.SampleTests.FailsNowAndThen'
called() { grep -q -- "$1" "$FAKE_GH/calls"; }
not_called_mutation() { ! grep -q '^mutation ' "$FAKE_GH/calls"; }
not_called() { [[ ! -f $FAKE_GH/calls ]]; }

pr OPEN pr-auto MERGEABLE - true -
run 7
check "a pull request with auto-merge is refreshed and re-enqueued" line "REFRESHED 7 (re-enqueued)"
check "through the queue only, with no strategy of its own" called '^pr merge 7 -R .* --auto$'

# Auto-merge must be set afterwards (#173): "gh pr merge --auto" can print that the
# queue sets the strategy and set nothing, as on two pull requests on 2026-12-09.
pr OPEN pr-auto MERGEABLE - true -
echo mutation >"$FAKE_GH/automerge"
run 7
check "auto-merge unset after gh pr merge: the mutation is tried" called '^mutation '
check "and then it counts as re-enqueued" line "SKIPPED 7 (up to date with main; re-enqueued)"
pr OPEN pr-auto MERGEABLE - true -
echo mutation >"$FAKE_GH/automerge"
run --regenerate 7
check "--regenerate on an up to date branch says its tables were rebuilt and matched" line "SKIPPED 7 (up to date with main; tables regenerated from the tree, nothing to rewrite; re-enqueued)"
pr OPEN pr-auto MERGEABLE - true -
echo never >"$FAKE_GH/automerge"
run 7
check "auto-merge that stays unset is reported as a failure" line "SKIPPED 7 (up to date with main; re-enqueue failed, auto-merge is still unset*"
check "the mutation was tried twice" test "$(grep -c '^mutation ' "$FAKE_GH/calls")" == 2
pr OPEN pr-auto MERGEABLE - true -
run 7
check "auto-merge that took needs no mutation" not_called_mutation

pr OPEN pr-auto MERGEABLE - true -
failed_run "$FLAKY"
run --rerun-flaky 7
check "a known flaky failure is run again" line "RERAN 7 *"
check "only the failed jobs" called '^run rerun 111 --failed'

pr OPEN pr-auto MERGEABLE - false -
failed_run "$FLAKY" Majik.Core.Tests.Rules.RealTests.Breaks
run --rerun-flaky 7
check "a real failure beside a flaky one needs an agent" line "NEEDS-AGENT 7 failed:*RealTests.Breaks*"
check "nothing is re-run or enqueued" not_called

pr OPEN pr-auto MERGEABLE - false -
failed_run "$FLAKY"
printf '2026-01-01T00:00:00.0Z      Failed: 2\n' >>"$FAKE_GH/log"
run --rerun-flaky 7
check "more failures than names read is not flaky" line "NEEDS-AGENT 7 *"

pr OPEN pr-auto MERGEABLE - false failed_checks
printf '111' >"$FAKE_GH/queue-run"
printf '222\tapi-tests\tfailure\n' >"$FAKE_GH/jobs"
printf '2026-01-01T00:00:00.0Z   Failed A.RealTests.Breaks [1 ms]\n2026-01-01T00:00:00.0Z      Failed: 1\n' >"$FAKE_GH/log"
run 7
check "dropped by the queue on a real failure needs an agent" line "NEEDS-AGENT 7 failed in the merge queue:*"
check "and is not enqueued again" not_called

pr OPEN pr-auto MERGEABLE - false failed_checks
printf '111' >"$FAKE_GH/queue-run"
printf '222\tbot-server-gate\tfailure\n' >"$FAKE_GH/jobs"
printf '2026-01-01T00:00:00.0Z   Failed %s [3 s]\n2026-01-01T00:00:00.0Z      Failed: 1\n' "$FLAKY" >"$FAKE_GH/log"
run 7
check "dropped by the queue on a flaky test is enqueued again" line "RERAN 7 (merge queue:*re-enqueued)"

rm -f "$FAKE_GH/calls"
printf '%s\n' 109 110 111 >"$FAKE_GH/queue-run"
run 7
check "a flaky test that failed in the queue 3 times needs an agent" line "NEEDS-AGENT 7 failed in the merge queue:*failed 3 times*"
check "and is not enqueued again" not_called

pr OPEN pr-auto MERGEABLE - false manual
run 7
check "taken out of the queue by hand is not enqueued again" line "SKIPPED 7 (up to date with main)"
check "nothing is called" not_called

pr OPEN pr-auto MERGEABLE - false dequeued
run 7
check "nor is a removal reason the script does not know" not_called

# Up to date with main, and CI failed only on generated tables: regenerate.
no_drift
pr OPEN pr-current MERGEABLE - false -
failed_run Majik.Core.Tests.Zones.ZoneFunnelScanTests.NoNewSiteGoesAroundTheZoneFunnel
drift MAJIK_UPDATE_ZONE_FUNNEL_SITES $ZONES '# kind\tfile\tcount\n'
run 7
check "a failure on a generated table alone is regenerated" line "REGENERATED 7*"
pr OPEN pr-current MERGEABLE - false -
failed_run Majik.Core.Tests.Zones.ZoneFunnelScanTests.NoNewSiteGoesAroundTheZoneFunnel
run 7
check "and needs an agent when regenerating changes nothing" line "NEEDS-AGENT 7 failed:*ZoneFunnelScanTests*"
no_drift

# Dropped by the queue because a generated table drifted in the merged tree (#173):
# regenerate and enqueue again; any other failure beside it is the agent's.
no_drift
pr OPEN pr-current MERGEABLE - false failed_checks
printf '111' >"$FAKE_GH/queue-run"
printf '222\tcore-tests\tfailure\n' >"$FAKE_GH/jobs"
printf '2026-01-01T00:00:00.0Z   Failed Majik.Core.Tests.CardData.UncalledOverloadGuardTests.NoCardGetsLess [1 ms]\n2026-01-01T00:00:00.0Z      Failed: 1\n' >"$FAKE_GH/log"
drift MAJIK_UPDATE_UNCALLED_OVERLOADS Majik.Core/CardData/uncalled-overload-losses.tsv 'Some Card\n'
run 7
check "a merge queue failure on a generated table alone is regenerated" line "REGENERATED 7 (re-enqueued)*"
check "and enqueued again" called '^pr merge 7 '
no_drift
pr OPEN pr-current MERGEABLE - false failed_checks
printf '111' >"$FAKE_GH/queue-run"
printf '222\tcore-tests\tfailure\n' >"$FAKE_GH/jobs"
printf '2026-01-01T00:00:00.0Z   Failed Majik.Core.Tests.CardData.UncalledOverloadGuardTests.NoCardGetsLess [1 ms]\n2026-01-01T00:00:00.0Z      Failed: 1\n' >"$FAKE_GH/log"
run 7
check "when the rebuilt table is the same the neighbours drifted it: enqueued again" line "RERAN 7 (merge queue: generated tables*re-enqueued)"
pr OPEN pr-current MERGEABLE - false failed_checks
printf '%s\n' 109 110 111 >"$FAKE_GH/queue-run"
printf '222\tcore-tests\tfailure\n' >"$FAKE_GH/jobs"
printf '2026-01-01T00:00:00.0Z   Failed Majik.Core.Tests.CardData.UncalledOverloadGuardTests.NoCardGetsLess [1 ms]\n2026-01-01T00:00:00.0Z      Failed: 1\n' >"$FAKE_GH/log"
run 7
check "a table that fails in the queue 3 times needs an agent" line "NEEDS-AGENT 7 failed in the merge queue:*UncalledOverloadGuardTests*"
check "and is not enqueued again" not_called
pr OPEN pr-current MERGEABLE - false failed_checks
printf '111' >"$FAKE_GH/queue-run"
printf '222\tcore-tests\tfailure\n' >"$FAKE_GH/jobs"
printf '2026-01-01T00:00:00.0Z   Failed Majik.Core.Tests.CardData.UncalledOverloadGuardTests.NoCardGetsLess [1 ms]\n2026-01-01T00:00:00.0Z   Failed A.RealTests.Breaks [1 ms]\n2026-01-01T00:00:00.0Z      Failed: 2\n' >"$FAKE_GH/log"
run 7
check "a generated table beside a real failure needs an agent, naming both" line "NEEDS-AGENT 7 failed in the merge queue:*RealTests.Breaks*"
check "and is not enqueued" not_called

pr OPEN pr-source CONFLICTING - true -
run 7
check "a conflicting pull request needs an agent" line "NEEDS-AGENT 7 *Source.cs*"
check "and is not enqueued" not_called

pr OPEN pr-auto MERGEABLE QUEUED false -
run 7
check "a queued pull request is left alone" line "SKIPPED 7 (in the merge queue)"

pr MERGED pr-auto UNKNOWN - false -
run 7
check "a merged pull request is skipped" line "SKIPPED 7 (merged)"

# ---- a workflow that cannot report a required check (#4948) ----------------------

DCO=.github/workflows/dco.yml
CI=.github/workflows/ci.yml
# run_row <id> <name> <status> <conclusion> <workflow file>
run_row() { printf '%s\t%s\t%s\t%s\t1\t%s\n' "$@" >>"$FAKE_GH/head-runs"; }
# As on #4835: a workflow file GitHub cannot parse gives a run named by its path,
# with no jobs. Dependabot's startup failure is on every head and reports no
# required check.
broken_dco() {
    pr OPEN "${1:-pr-broken}" MERGEABLE - true -
    echo build-test >"$FAKE_GH/check-runs"
    run_row 11 CI completed success $CI
    run_row 12 'Dependabot auto-merge' completed startup_failure .github/workflows/dependabot-automerge.yml
    run_row 13 $DCO completed failure $DCO
    echo 0 >"$FAKE_GH/job-count"
}

broken_dco
run 7
check "a required check whose workflow file is broken is reported" line "WORKFLOW-BROKEN 7 $DCO"
check "with its own exit code" test "$CODE" == 3
check "main is not merged in" untouched pr-broken
check "and nothing is re-run or enqueued" not_called

pr OPEN pr-broken MERGEABLE - true -
echo dco >"$FAKE_GH/check-runs"
run_row 14 CI completed startup_failure $CI
run 7
check "so is a startup failure" line "WORKFLOW-BROKEN 7 $CI"

pr OPEN pr-broken MERGEABLE - true -
failed_run "$FLAKY"
echo build-test >"$FAKE_GH/check-runs"
run_row 13 $DCO completed failure $DCO
echo 0 >"$FAKE_GH/job-count"
run --rerun-flaky 7
check "it comes before a flaky re-run" line "WORKFLOW-BROKEN 7 *"
check "which does not happen" not_called

broken_dco
run --check-only 7
check "--check-only reports it too" line "WORKFLOW-BROKEN 7 $DCO"
check "with the same exit code" test "$CODE" == 3
check "and touches nothing" untouched pr-broken
check "and calls nothing" not_called

broken_dco
printf 'build-test\ndco\n' >"$FAKE_GH/check-runs"
run --check-only 7
check "a required check that reported is not broken" line "WAITING 7 (auto-merge on)"

broken_dco
echo 2 >"$FAKE_GH/job-count"
run --check-only 7
check "a failed run that had jobs is not a broken file" line "WAITING 7 *"

broken_dco
rm "$FAKE_GH/job-count"
run --check-only 7
check "jobs that cannot be read are not called healthy" line "SKIPPED 7 (could not read its checks*"

broken_dco
run_row 15 DCO in_progress - $DCO
run --check-only 7
check "nor is it while another run of the workflow is going" line "WAITING 7 *"

pr OPEN pr-broken MERGEABLE - true -
run_row 12 'Dependabot auto-merge' completed startup_failure .github/workflows/dependabot-automerge.yml
run --check-only 7
check "nor a startup failure of a workflow that reports no required check" line "WAITING 7 *"
check "exit code 0" test "$CODE" == 0

# GitHub clears auto-merge when it queues a pull request.
pr OPEN pr-broken MERGEABLE AWAITING_CHECKS false failed_checks
run --check-only 7
check "a queue entry means queued, whatever the auto-merge flag says" line "QUEUED 7 (awaiting_checks)"

pr OPEN pr-broken MERGEABLE - false failed_checks
run --check-only 7
check "removed by the queue is a drop" line "DROPPED 7 (failed_checks)"

pr OPEN pr-broken MERGEABLE - true failed_checks
run --check-only 7
check "unless it is waiting to be added again" line "WAITING 7 (auto-merge on)"

pr OPEN pr-broken MERGEABLE - false manual
run --check-only 7
check "taken out by hand is not a drop" line "WAITING 7 (not queued, auto-merge off)"

pr MERGED pr-broken UNKNOWN - false -
run --check-only 7
check "a merged pull request is said to be merged" line "MERGED 7"
check "--check-only never moved the branch" untouched pr-broken
check "and called nothing" not_called

# ---- a new generated table must be listed (#5085) --------------------------------

new_tree=$T/new-table
git init -q "$new_tree" && printf 'a\n' >"$new_tree/new-inventory.tsv" && git -C "$new_tree" add -A
found=$(unlisted "$new_tree"); code=$?
check "a new table that is not listed fails" test "$code" == 1
check "and is named" grep -q 'unlisted table new-inventory.tsv' <<<"$found"
git -C "$new_tree" rm -qf new-inventory.tsv
echo 'var x = "MAJIK_UPDATE_NEW_TABLE";' >"$new_tree/A.cs" && git -C "$new_tree" add -A
check "so does a new switch" grep -q 'unlisted switch MAJIK_UPDATE_NEW_TABLE' <<<"$(unlisted "$new_tree")"

# A branch from before the split (#4898): the old file is gone, the folder is rebuilt.
no_drift
drift MAJIK_REGEN_OPENAPI Majik.Server.Tests/Snapshots/openapi/document.json 'rebuilt\n'
export MAJIK_REGEN_OPENAPI=1  # left in the shell: the guards must not see it
run --branch pr-old-snapshot
unset MAJIK_REGEN_OPENAPI
check "a conflict in the old OpenAPI file is regenerated" line "REGENERATED pr-old-snapshot*"
check "by its generator" grep -q '^MAJIK_REGEN_OPENAPI .*OpenApiContractDriftTests' "$FAKE_GH/dotnet-calls"
check "the old file stays deleted" test -z "$(git -C "$T/origin.git" ls-tree pr-old-snapshot Majik.Server.Tests/Snapshots/openapi.v1.json)"
check "the folder is the rebuilt one" test "$(file pr-old-snapshot Majik.Server.Tests/Snapshots/openapi/document.json)" == rebuilt
check "and the guard run had no switch" grep -q '^check .*OpenApiContractDriftTests' "$FAKE_GH/dotnet-calls"

check "main was never pushed to" test "$(tip main)" == "$main_before"

# ---- rows only: what CI does after main moves (#4897) ----------------------------

low() { sed -i "s/^S	$1	.*/S	$1	$2/" Majik.Core/BannedApiBaseline.tsv; }
# A driver of the pull request's own, which must never run.
own_driver() { sed -i "1a open(r'$T/pr-code-ran', 'w').close()" scripts/merge-rows.py; }
branch rows-first 'low a.cs 4; growth k'
branch rows-second 'low b.cs 2; own_driver'
branch rows-clean 'echo c >rows-clean.txt'
branch rows-source 'low b.cs 2; echo "class Source { int a = 4; }" >Majik.Core/Source.cs'
branch rows-same 'printf "r	k	0	1	other
" >>Majik.TestSupport/ratchet-growth.tsv'
branch rows-sneak 'echo "Majik.Core/Source.cs merge=majik-rows" >>.gitattributes; echo "class Source { int a = 5; }" >Majik.Core/Source.cs'
branch rows-refused 'low c.cs 1; low b.cs 3'
branch rows-dry 'low b.cs 1'
printf '#!/bin/sh
[ "$1" != refs/heads/rows-refused ]
' >"$T/origin.git/hooks/update"
chmod +x "$T/origin.git/hooks/update"
# The first pull request lands, and main also changes the source.
git merge -q --ff-only rows-first
echo 'class Source { int a = 6; }' >Majik.Core/Source.cs
git commit -qam 'after the first' && git push -q origin main
main_before=$(git rev-parse main)

check "the second conflicts for a text merge, as on GitHub"     bash -c '! git merge-tree --write-tree main rows-second'
run --rows-only rows-second
check "neighbouring rows are merged and pushed" line "REFRESHED rows-second (rows merged: Majik.Core/BannedApiBaseline.tsv)"
check "with both counts" test "$(file rows-second Majik.Core/BannedApiBaseline.tsv)" ==     "$(printf '# symbol	file	count
S	a.cs	4
S	b.cs	2
S	c.cs	3')"
check "as a merge of main on the branch head" test "$(git -C "$T/origin.git" rev-parse rows-second^1 rows-second^2)" ==     "$(git rev-parse rows-second main)"
check "signed off" grep -q 'Signed-off-by: Tester' <<<"$(git -C "$T/origin.git" log -1 --format=%B rows-second)"
check "no code of the pull request ran" test ! -e "$T/pr-code-ran"

run --rows-only rows-clean
check "a branch with no conflict is left alone" line "SKIPPED rows-clean (no conflict with main)"
check "untouched" untouched rows-clean

run --rows-only rows-source
check "a source conflict beside a table is left alone" line "SKIPPED rows-source (conflicts outside*Majik.Core/Source.cs*"
check "untouched" untouched rows-source
check "and is no failure of the run" test "$CODE" == 0

run --rows-only rows-same
check "a row both sides changed is left alone" line "SKIPPED rows-same (both sides changed a row*"
check "untouched" untouched rows-same

run --rows-only rows-sneak
check "the branch's own .gitattributes does not count" line "SKIPPED rows-sneak (conflicts outside*Majik.Core/Source.cs*"
check "untouched" untouched rows-sneak

run --rows-only rows-refused
check "a refused push is a failure" line "NEEDS-AGENT rows-refused push refused*"
check "exit code 1" test "$CODE" == 1

run --dry-run --rows-only rows-dry
check "a dry run says what it would do" line "REFRESHED rows-dry (rows merged:*dry run: nothing pushed)"
check "and pushes nothing" untouched rows-dry

run --rows-only main
check "main is never pushed to" line "SKIPPED main *"
check "nor was it moved" test "$(tip main)" == "$main_before"
check "no merge file is left" test -z "$(git status --porcelain)"
check "no worktree, ref or temporary folder is left" no_leftovers

# ---- a branch that adds a ban (#5184, as on #5175) --------------------------------

BASELINE=Majik.Core/BannedApiBaseline.tsv
# row <after file> <symbol> <file> <count>: a baseline row after S's row of that file
row() { sed -i "/^S\t$1\t/a $2\t$3\t$4" $BASELINE; }
# uses <symbol file count>...: what the build of the merged tree reports
uses() { printf '%s\t%s\t%s\n' "$@" >"$FAKE_GH/uses"; }

branch pr-ban 'row a.cs New a.cs 2; growth New'
branch pr-ban-raised 'row a.cs New a.cs 2; growth New'
branch pr-ban-twice 'row c.cs Twice c.cs 2'
# main adds rows to the same table, beside the branch's, and lowers one.
row a.cs S aa.cs 1; row a.cs Twice a.cs 1; low b.cs 3; growth m
git commit -qam 'main adds rows' && git push -q origin main
main_before=$(git rev-parse main)
check "the baseline conflicts for a text merge" bash -c '! git merge-tree --write-tree main pr-ban'

no_drift
uses New a.cs 2  S a.cs 4  Twice a.cs 1  S aa.cs 1  S b.cs 3  S c.cs 3
run --branch pr-ban
check "a branch that adds a ban is refreshed" line "REGENERATED pr-ban*"
check "it holds main" merged pr-ban
check "with the new ban's row and main's" test "$(file pr-ban $BASELINE | grep -v '^#')" == \
    "$(printf '%s\t%s\t%s\n' New a.cs 2  S a.cs 4  Twice a.cs 1  S aa.cs 1  S b.cs 3  S c.cs 3)"
check "and both growth rows" test "$(file pr-ban Majik.TestSupport/ratchet-growth.tsv | grep -cE '^r.(New|m).')" == 2

no_drift
uses New a.cs 2  New aa.cs 1  S a.cs 4  Twice a.cs 1  S aa.cs 1  S b.cs 3  S c.cs 3
run --branch pr-ban-raised
check "more uses of the new ban than the branch recorded need an agent" line "NEEDS-AGENT pr-ban-raised *baseline would grow*"
check "the branch is untouched" untouched pr-ban-raised

no_drift
uses S a.cs 4  Twice a.cs 1  S aa.cs 1  S b.cs 3  S c.cs 3  Twice c.cs 2
run --branch pr-ban-twice
check "a total above both parents needs an agent" line "NEEDS-AGENT pr-ban-twice *regression*Twice 3*"
check "the branch is untouched" untouched pr-ban-twice

check "nothing of those is left either" no_leftovers

if ((failures)); then
    echo "pr-refresh: $failures check(s) failed"
    exit 1
fi
echo "pr-refresh: every check passed"
