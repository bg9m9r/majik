#!/usr/bin/env bash
# Tests of tools/pr-refresh.sh (#4925): a throwaway repository with a local
# "origin", and stand-ins for gh and dotnet. No network, no build; under a minute.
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

repo=$(cd "$here/.." && pwd)
# Every table scripts/merge-rows.py lists is generated or kept by hand here.
tables_known() (
    source "$here/pr-refresh.sh"
    cd "$repo" || exit 1
    patterns=$(sed -nE '/^TABLES = \[/,/^\]/s/^ *\("([^"]+)".*/\1/p' scripts/merge-rows.py)
    [[ -n $patterns ]] || exit 1
    while IFS= read -r pattern; do
        while IFS= read -r path; do
            [[ $(kind_of "$path") != source ]] || { echo "kind_of does not know $path" >&2; exit 1; }
        done < <(git ls-files -- ":(glob)$pattern")
    done <<<"$patterns"
)
# Every generator names tests, a switch and files that exist: a renamed or moved
# one would only show up in the middle of a refresh.
generators_exist() (
    source "$here/pr-refresh.sh"
    cd "$repo" || exit 1
    status=0
    while IFS='|' read -r name switch project test stage; do
        [[ -n $name && $name != banned ]] || continue
        for one in ${test//,/ }; do
            file=$(git grep -lE "class ${one%%.*}\b" -- "$project" | head -1)
            [[ -n $file ]] && grep -q " ${one#*.}" "$file" || { echo "$name: no test $one in $project" >&2; status=1; }
        done
        git grep -q "$switch" -- "$project" || { echo "$name: no switch $switch" >&2; status=1; }
        [[ -n $(git ls-files -- "$stage") ]] || { echo "$name: nothing at $stage" >&2; status=1; }
    done <<<"$GENERATORS"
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
check "every required check names a workflow file that has its job" required_checks_exist
check "every generated table is one the script knows" tables_known
check "every generator names tests, a switch and files that exist" generators_exist

# ---- stand-ins ----------------------------------------------------------------

cat >"$T/bin/dotnet" <<'EOF'
#!/usr/bin/env bash
# FAKE_DOTNET: fail | nomatch | (writes the record, as the generator test would)
[[ $1 == test ]] || exit 0
echo "$*" >>"$FAKE_GH/dotnet-calls"
case ${FAKE_DOTNET:-} in
    fail) echo "Failed!  - Failed:     1, Passed:     0"; exit 1 ;;
    nomatch) echo "No test matches the given testcase filter"; exit 0 ;;
esac
[[ ${MAJIK_UPDATE_CARD_RECORDS:-} != 1 ]] || printf 'line\t1\tregenerated\r\n' >Majik.Core/CardData/Records/a-card.tsv
echo "Passed!  - Failed:     0, Passed:     1, Skipped:     0, Total:     1"
EOF

cat >"$T/bin/gh" <<'EOF'
#!/usr/bin/env bash
# Answers from the files in $FAKE_GH (already in the shape the -q filter gives).
answer() { [[ ! -f $FAKE_GH/$1 ]] || cat "$FAKE_GH/$1"; }
[[ $2 != --allow-escape-sequences ]] || set -- "$1" "${@:3}"
case "$1 $2" in
    "api graphql") answer pr ;;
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
export PATH="$T/bin:$PATH" FAKE_GH=$T/gh

# ---- the repository -----------------------------------------------------------

git init -q --bare -b main "$T/origin.git"
git clone -q "$T/origin.git" "$T/clone" 2>/dev/null
cd "$T/clone" || exit 1
git switch -q -c main 2>/dev/null
mkdir -p tools scripts Majik.Core/CardData/Records Majik.TestSupport
cp "$here/pr-refresh.sh" tools/
# The real list may be empty: the copy under test gets a sample entry.
sed -i '/^FLAKY_TESTS=($/a SampleTests.FailsNowAndThen' tools/pr-refresh.sh
cp "$here/../scripts/merge-rows.py" scripts/
printf '#!/usr/bin/env bash\nshift\nexec "$@"\n' >tools/test-slot.sh
chmod +x tools/*.sh
printf 'line\t1\tbase\n' >Majik.Core/CardData/Records/a-card.tsv
printf '# ratchet\tkey\tfrom\tto\twhy\n' >Majik.TestSupport/ratchet-growth.tsv
echo 'class Source { int a = 1; }' >Majik.Core/Source.cs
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
branch pr-generated 'record theirs-pr'
branch pr-rows 'growth b'
branch pr-source 'record theirs-pr; echo "class Source { int a = 2; }" >Majik.Core/Source.cs'
branch pr-fail 'record theirs-pr'
branch pr-nomatch 'record theirs-pr'
branch pr-dry 'record theirs-pr'
branch pr-auto 'echo y >auto.txt'
branch pr-broken 'echo z >broken.txt'

record from-main
growth a
echo 'class Source { int a = 3; }' >Majik.Core/Source.cs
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

run --branch pr-generated
check "a conflict in a generated file is regenerated" line "REGENERATED pr-generated*"
check "the pushed record is the regenerated one, with LF" \
    test "$(file pr-generated Majik.Core/CardData/Records/a-card.tsv | od -c)" == "$(printf 'line\t1\tregenerated\n' | od -c)"
check "only the generator test ran" grep -q 'CardRecordGuardTests.EveryCardWithADefinition' "$FAKE_GH/dotnet-calls"
check "the merge commit is signed off" grep -q 'Signed-off-by: Tester' <<<"$(git -C "$T/origin.git" log -1 --format=%B pr-generated)"
check "it holds main" merged pr-generated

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

run --dry-run --branch pr-dry
check "a dry run says what it would do" line "REGENERATED pr-dry (dry run*"
check "and pushes nothing" untouched pr-dry

run --branch main
check "main is never pushed to" line "SKIPPED main *"

# pr <state> <branch> <mergeable> <merge queue entry or -> <auto-merge> <last removal reason>
pr() {
    rm -f "$FAKE_GH"/{calls,head-runs,queue-run,jobs,log,check-runs,job-count}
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
not_called() { [[ ! -f $FAKE_GH/calls ]]; }

pr OPEN pr-auto MERGEABLE - true -
run 7
check "a pull request with auto-merge is refreshed and re-enqueued" line "REFRESHED 7 (re-enqueued)"
check "through the queue only" called '^pr merge 7 -R .* --squash --auto$'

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

if ((failures)); then
    echo "pr-refresh: $failures check(s) failed"
    exit 1
fi
echo "pr-refresh: every check passed"
