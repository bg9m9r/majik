#!/usr/bin/env bash
# Tests of tools/pr-shepherd.sh (#5369): canned GraphQL answers, and stand-ins for
# gh, pr-refresh.sh and sleep. No network, nothing written to GitHub, a few seconds.
#   tools/pr-shepherd.tests.sh
set -uo pipefail

here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
repo=$(cd "$here/.." && pwd)
T=$(mktemp -d "${TMPDIR:-/tmp}/pr-shepherd-tests.XXXXXX")
trap 'rm -rf "$T"' EXIT
export TMPDIR=$T/tmp
mkdir -p "$TMPDIR" "$T/bin" "$T/gh"

failures=0
check() { # check <what> <command...>
    local what=$1
    shift
    if "$@" >/dev/null 2>&1; then echo "ok   $what"; else echo "FAIL $what"; failures=$((failures + 1)); fi
}
has() { grep -qF -- "$1" <<<"$OUT"; }       # has <text>: the output holds it
lacks() { ! grep -qF -- "$1" <<<"$OUT"; }
called() { grep -qF -- "$1" "$FAKE_GH/calls" 2>/dev/null; }
uncalled() { ! grep -qF -- "$1" "$FAKE_GH/calls" 2>/dev/null; }
count_calls() { grep -cF -- "$1" "$FAKE_GH/calls" 2>/dev/null || true; }

# ---- stand-ins ------------------------------------------------------------------

cat >"$T/bin/gh" <<'EOF'
#!/usr/bin/env bash
# The graphql answer is $FAKE_GH/graphql.json, or the n-th of $FAKE_GH/seq/<n> (a
# file starting with "ERROR " fails with the rest as its message). Writes are only
# logged, in $FAKE_GH/calls.
case "$1 $2" in
    "api graphql")
        n=$(($(cat "$FAKE_GH/graphql-count" 2>/dev/null || echo 0) + 1))
        echo "$n" >"$FAKE_GH/graphql-count"
        file=$FAKE_GH/graphql.json
        [[ ! -f $FAKE_GH/seq/$n ]] || file=$FAKE_GH/seq/$n
        if [[ $(head -c 6 "$file") == ERROR\  ]]; then tail -c +7 "$file" >&2; exit 1; fi
        cat "$file"
        ;;
    "api -X")
        shift 2
        path=$1
        shift
        echo "POST $path $*" >>"$FAKE_GH/calls"
        ;;
    "label create") echo "label create $*" >>"$FAKE_GH/calls" ;;
    *) echo "unexpected: gh $*" >&2; exit 1 ;;
esac
EOF
cat >"$T/bin/pr-refresh" <<'EOF'
#!/usr/bin/env bash
# Prints the line of $FAKE_GH/refresh-<PR> (nothing when there is none).
echo "refresh $*" >>"$FAKE_GH/calls"
pr=${@: -1}
[[ ! -f $FAKE_GH/refresh-$pr ]] || cat "$FAKE_GH/refresh-$pr"
EOF
cat >"$T/bin/sleepstub" <<'EOF'
#!/usr/bin/env bash
echo "$*" >>"$FAKE_GH/sleeps"
EOF
chmod +x "$T/bin/gh" "$T/bin/pr-refresh" "$T/bin/sleepstub"
export PATH="$T/bin:$PATH" FAKE_GH=$T/gh
export SHEPHERD_REFRESH=$T/bin/pr-refresh SHEPHERD_SLEEP=$T/bin/sleepstub SHEPHERD_STATE=$T/state
NOW=1800000000

# world <spec> — the pull requests GraphQL answers, from a JSON list. Each entry:
# n; draft; auto; queue; labels; mergeable; mss; committed (seconds ago); updated;
# contexts ([name, status, conclusion]); comments; event ([type, reason, seconds ago]).
cat >"$T/world.py" <<'EOF'
import json, sys
from datetime import datetime, timezone
now = int(sys.argv[1])
def iso(ago):
    return datetime.fromtimestamp(now - ago, timezone.utc).strftime('%Y-%m-%dT%H:%M:%SZ')
nodes = []
for p in json.load(sys.stdin):
    contexts = []
    for name, status, conclusion in p.get('contexts', []):
        contexts.append({'name': name, 'status': status, 'conclusion': conclusion})
    event = p.get('event')
    events = []
    if event and event[0] == 'REMOVED':
        events = [{'__typename': 'RemovedFromMergeQueueEvent', 'reason': event[1], 'createdAt': iso(event[2])}]
    elif event:
        events = [{'__typename': 'AddedToMergeQueueEvent'}]
    nodes.append({
        'number': p['n'], 'title': 't', 'headRefOid': p.get('sha', '%040d' % p['n']),
        'isDraft': p.get('draft', False), 'mergeable': p.get('mergeable', 'MERGEABLE'),
        'mergeStateStatus': p.get('mss', 'BLOCKED'), 'updatedAt': iso(p.get('updated', 100000)),
        'labels': {'nodes': [{'name': x} for x in p.get('labels', [])]},
        'autoMergeRequest': {'enabledAt': iso(0)} if p.get('auto') else None,
        'mergeQueueEntry': {'state': p.get('queue_state', 'QUEUED'), 'position': 1} if p.get('queue') else None,
        'comments': {'nodes': [{'body': b} for b in p.get('comments', [])]},
        'timelineItems': {'nodes': events},
        'commits': {'nodes': [{'commit': {'oid': 'x', 'committedDate': iso(p.get('committed', 100000)), 'pushedDate': None,
            'statusCheckRollup': {'contexts': {'nodes': contexts}} if contexts else None}}]},
    })
print(json.dumps({'data': {'repository': {'pullRequests': {'pageInfo': {'hasNextPage': False}, 'nodes': nodes}}}}))
EOF
PY=$(command -v python || command -v python3)
world() { printf '%s' "$1" | "$PY" "$T/world.py" "$NOW" >"$FAKE_GH/graphql.json"; }

# fresh — nothing recorded, nothing answered
fresh() { rm -rf "$FAKE_GH" "$T/state"; mkdir -p "$FAKE_GH/seq"; }
# shep <args> — one run of the script; OUT and CODE
shep() {
    OUT=$(SHEPHERD_NOW=$NOW bash "$here/pr-shepherd.sh" "$@" 2>"$T/stderr")
    CODE=$?
    OUT=${OUT//$'\r'/}
}
now_is() { NOW=$1; }

# Contexts of a pull request in the shapes CI gives.
CI_RUNNING='[["dco","COMPLETED","SUCCESS"],["core-tests (engine)","IN_PROGRESS",""],["api-tests (rest)","IN_PROGRESS",""],["bot-server-gate (gate)","IN_PROGRESS",""],["submit-nuget","COMPLETED","SUCCESS"]]'
CI_GREEN='[["dco","COMPLETED","SUCCESS"],["core-tests (engine)","COMPLETED","SUCCESS"],["api-tests (rest)","COMPLETED","SUCCESS"],["bot-server-gate (gate)","COMPLETED","SUCCESS"],["build-test","COMPLETED","SUCCESS"],["gate-allow-list-item","COMPLETED","SKIPPED"]]'
CI_NO_BUILD_TEST='[["dco","COMPLETED","SUCCESS"],["core-tests (engine)","COMPLETED","SUCCESS"],["api-tests (rest)","COMPLETED","SUCCESS"],["bot-server-gate (gate)","COMPLETED","SUCCESS"]]'
CI_RED='[["dco","COMPLETED","SUCCESS"],["core-tests (engine)","COMPLETED","FAILURE"],["api-tests (rest)","IN_PROGRESS",""],["bot-server-gate (gate)","COMPLETED","FAILURE"],["security/snyk","COMPLETED","FAILURE"]]'
SIDE_ONLY='[["submit-nuget","COMPLETED","SUCCESS"],["auto-merge","COMPLETED","SKIPPED"]]'

# ---- the script keeps up with the workflows ---------------------------------------

jobs_known() (
    # shellcheck disable=SC1091  # the script under test is checked as a file of its own
    source "$here/pr-shepherd.sh"
    # every job of ci.yml but the one that only runs for an allow-list change
    # starts as a check the script reads as "CI started"
    status=0
    while read -r job; do
        [[ $job == gate-allow-list-item || $job == push ]] && continue
        grep -qE "^($CI_JOBS)( \\(|\$)" <<<"$job" || { echo "ci.yml job $job is not in CI_JOBS" >&2; status=1; }
    done < <(sed -nE 's/^  ([a-z-]+):$/\1/p' "$repo/.github/workflows/ci.yml")
    grep -qE '^  dco:$' "$repo/.github/workflows/dco.yml" || status=1
    exit $status
)
check "every job of ci.yml counts as CI having started" jobs_known

# ---- one pull request in each state -----------------------------------------------

fresh
world '[{"n":1,"queue":true,"event":["ADDED"],"contexts":'"$CI_GREEN"'}]'
shep --once
check "a queue entry is MERGING (auto-merge is cleared by the queue)" has "1 MERGING"
check "and nothing is written" test ! -s "$FAKE_GH/calls"
check "QUIET when nothing needs an agent" test "${OUT##*$'\n'}" == QUIET
check "exit 0" test "$CODE" == 0
check "one GraphQL call for every pull request" test "$(cat "$FAKE_GH/graphql-count")" == 1

fresh
world '[{"n":2,"auto":true,"committed":300,"updated":300,"contexts":'"$CI_RUNNING"'}]'
shep --once
check "checks running are WAITING" has "2 WAITING (running:"
check "and say nothing else" test "${OUT##*$'\n'}" == QUIET

fresh
world '[{"n":3,"auto":true,"committed":30,"updated":30,"contexts":[]}]'
shep --once
check "no CI 30 s after a push is within the grace period" has "3 WAITING (30 s since the push; grace 90 s)"
check "no label" uncalled "labels"

# NO-CI: nothing started for 10 minutes. A commit made long ago does not count if
# the pull request was updated (pushed) lately.
fresh
world '[{"n":4,"auto":true,"committed":3000,"updated":30,"contexts":[]}]'
shep --once
check "an old commit pushed just now is WAITING, not NO-CI" has "4 WAITING"
now_is $((NOW + 700))
world '[{"n":4,"auto":true,"committed":3700,"updated":700,"contexts":[]}]'
shep --once
check "10 minutes without any CI is NO-CI" has "4 NO-CI CI and dco never started"
check "the label is added" called "POST repos/Majik-Gaming/majik/issues/4/labels -f labels[]=needs-agent"
check "with one comment" test "$(count_calls issues/4/comments)" == 1
check "that says CI never started for the commit" called "CI never started for 0000000"
check "carries the hidden marker for the head commit" called "<!-- pr-shepherd:noci:0000000000000000000000000000000000000004 -->"
check "WAKE names the pull request" test "${OUT##*$'\n'}" == "WAKE 4"
check "the label is created on the repository" called "label create needs-agent -R Majik-Gaming/majik"
shep --once
check "a second pass for the same commit is silent" has "(reported for 0000000)"
check "no second comment" test "$(count_calls issues/4/comments)" == 1
check "and QUIET" test "${OUT##*$'\n'}" == QUIET
now_is 1800000000

# Only a side workflow ran: CI and dco never started.
fresh
world '[{"n":5,"auto":true,"mss":"BLOCKED","committed":900,"updated":900,"contexts":'"$SIDE_ONLY"'}]'
shep --once
check "only submit-nuget ran: NO-CI" has "5 NO-CI CI and dco never started"
check "WAKE 5" test "${OUT##*$'\n'}" == "WAKE 5"
# dco alone missing
fresh
world '[{"n":5,"auto":true,"committed":900,"updated":900,"contexts":[["core-tests (engine)","IN_PROGRESS",""]]}]'
shep --once
check "dco missing alone is named" has "5 NO-CI dco never started"
# a pull request nobody asked to merge is not judged
fresh
world '[{"n":6,"committed":900,"updated":900,"contexts":[]}]'
shep --once
check "no auto-merge, no queue, no label: not watched, no line" test -z "${OUT%QUIET}"
fresh
world '[{"n":6,"labels":["shepherd"],"committed":900,"updated":900,"contexts":[]}]'
shep --once
check "the label shepherd opts a pull request in" has "6 NO-CI"

# A marker already in the comments (a script run elsewhere): nothing is added.
fresh
world '[{"n":7,"auto":true,"committed":900,"updated":900,"contexts":[],"comments":["x <!-- pr-shepherd:noci:0000000000000000000000000000000000000007 -->"]}]'
shep --once
check "a comment with the marker for this commit is found" has "7 NO-CI (reported for"
check "nothing written" test ! -s "$FAKE_GH/calls"

# CI jobs done, build-test never reported.
fresh
world '[{"n":8,"auto":true,"committed":900,"updated":900,"contexts":'"$CI_NO_BUILD_TEST"'}]'
shep --once
check "all CI jobs done and no build-test: waiting at first" has "8 WAITING (CI jobs done, waiting for build-test"
now_is $((NOW + 400))
world '[{"n":8,"auto":true,"committed":900,"updated":900,"contexts":'"$CI_NO_BUILD_TEST"'}]'
shep --once
check "still absent 5 minutes later: NO-CI" has "8 NO-CI build-test never reported"
check "labelled" called "issues/8/labels"
now_is 1800000000

# Green and waiting for the queue, or green with nothing wanted.
fresh
world '[{"n":9,"auto":true,"committed":900,"updated":900,"contexts":'"$CI_GREEN"'},{"n":10,"labels":["shepherd"],"committed":900,"updated":900,"contexts":'"$CI_GREEN"'}]'
shep --once
check "green with auto-merge on, not queued yet: WAITING" has "9 WAITING (green; auto-merge on, not queued yet)"
check "green, auto-merge off, watched by label: OK" has "10 OK (green; auto-merge off)"

# Green and auto-merge on, but no queue entry long after the push: STUCK.
fresh
world '[{"n":40,"auto":true,"committed":1500,"updated":1500,"contexts":'"$CI_GREEN"'}]'
echo "SKIPPED 40 (up to date with main; re-enqueued)" >"$FAKE_GH/refresh-40"
shep --once
check "green, auto-merge on, never queued for 25 minutes: STUCK, handed to pr-refresh" has "40 REFRESHED"
check "pr-refresh is asked" called "refresh --rerun-flaky 40"
check "no label when pr-refresh fixed it" uncalled "labels"
fresh
world '[{"n":41,"auto":true,"committed":1500,"updated":1500,"contexts":'"$CI_GREEN"'}]'
echo "NEEDS-AGENT 41 failed: x" >"$FAKE_GH/refresh-41"
shep --once
check "pr-refresh cannot fix a stuck pull request: labelled" called "issues/41/labels -f labels[]=needs-agent"
check "WAKE 41" test "${OUT##*$'\n'}" == "WAKE 41"
# Green, label shepherd, auto-merge off for a long time: IDLE, one comment, no refresh.
fresh
world '[{"n":42,"labels":["shepherd"],"committed":2400,"updated":2400,"contexts":'"$CI_GREEN"'}]'
shep --once
check "green with the label and auto-merge off for 40 minutes: IDLE" has "42 IDLE green for 40 min, auto-merge off"
check "labelled with one comment" test "$(count_calls issues/42/comments)" == 1
check "pr-refresh is not run (auto-merge is a person's decision)" uncalled "refresh "
shep --once
check "once for each head commit" test "$(count_calls issues/42/comments)" == 1

# A green pull request nobody queued (#173): no auto-merge, no label.
fresh
world '[{"n":50,"committed":1500,"updated":1500,"contexts":'"$CI_GREEN"'}]'
shep --once
check "green, auto-merge off, no label, 25 minutes: UNQUEUED" has "50 UNQUEUED green for 25 min, auto-merge off, not queued"
check "labelled with one comment" called "issues/50/labels -f labels[]=needs-agent"
check "and WAKE 50" test "${OUT##*$'\n'}" == "WAKE 50"
check "the script never sets auto-merge or runs pr-refresh" uncalled "refresh "
check "no merge call of any kind" uncalled "pr merge"
shep --once
check "reported once for each head commit" test "$(count_calls issues/50/comments)" == 1
check "later passes say so, quietly" has "50 UNQUEUED (reported for"

fresh
world '[{"n":51,"committed":600,"updated":600,"contexts":'"$CI_GREEN"'},{"n":52,"labels":["hold"],"committed":3000,"updated":3000,"contexts":'"$CI_GREEN"'},{"n":53,"committed":3000,"updated":3000,"contexts":'"$CI_RED"'},{"n":54,"draft":true,"committed":3000,"updated":3000,"contexts":'"$CI_GREEN"'}]'
shep --once
check "green for 10 minutes only: not yet" lacks "51 "
check "label hold opts out" lacks "52 "
check "a red pull request nobody queued is not judged" lacks "53 "
check "nor is a draft" lacks "54 "
check "nothing written" test ! -s "$FAKE_GH/calls"
fresh
world '[{"n":55,"committed":3000,"updated":3000,"contexts":'"$CI_RUNNING"'}]'
shep --once
check "checks still running are not UNQUEUED" lacks "55 "

# A queue entry the queue cannot build: UNMERGEABLE, reported once it has lasted.
fresh
world '[{"n":56,"queue":true,"queue_state":"UNMERGEABLE","contexts":'"$CI_GREEN"'}]'
shep --once
check "UNMERGEABLE is seen first, not labelled at once" has "56 UNMERGEABLE (queue entry UNMERGEABLE, first seen 0 s ago)"
check "so no label yet" uncalled "labels"
now_is $((NOW + 200))
world '[{"n":56,"queue":true,"queue_state":"UNMERGEABLE","contexts":'"$CI_GREEN"'}]'
shep --once
check "after 3 minutes it is reported" has "56 UNMERGEABLE queue entry UNMERGEABLE for 200 s"
check "labelled with one comment" test "$(count_calls issues/56/comments)" == 1
check "WAKE 56" test "${OUT##*$'\n'}" == "WAKE 56"
shep --once
check "and only once" test "$(count_calls issues/56/comments)" == 1
now_is "$NOW"

# A drop whose merge_group run failed on a generated table: pr-refresh regenerates and enqueues.
fresh
world '[{"n":57,"committed":3000,"updated":3000,"event":["REMOVED","FAILED_CHECKS",300],"contexts":'"$CI_GREEN"'}]'
echo "REGENERATED 57 (re-enqueued)(rewrote scripts/rules-map.tsv)" >"$FAKE_GH/refresh-57"
shep --once
check "a drop on generated tables is handed to pr-refresh" called "refresh --rerun-flaky 57"
check "REFRESHED, no label" has "57 REFRESHED"
check "no needs-agent" uncalled "labels"
fresh
world '[{"n":58,"committed":3000,"updated":3000,"event":["REMOVED","FAILED_CHECKS",300],"contexts":'"$CI_GREEN"'}]'
echo "NEEDS-AGENT 58 failed in the merge queue: A.RealTests.Breaks" >"$FAKE_GH/refresh-58"
shep --once
check "a real merge_group failure is labelled" called "issues/58/labels -f labels[]=needs-agent"
check "with the test names in the comment" called "A.RealTests.Breaks"

# ---- RED ----------------------------------------------------------------------------

fresh
world '[{"n":11,"auto":true,"committed":900,"updated":900,"contexts":'"$CI_RED"'}]'
echo "NEEDS-AGENT 11 failed: Majik.X.Fails" >"$FAKE_GH/refresh-11"
shep --once
check "a failed required check names the failed checks (RED, then NEEDS-AGENT once labelled)" has "11 NEEDS-AGENT failed: bot-server-gate (gate), core-tests (engine) (auto-merge on)"
check "a failure of a check that is not required is not named" lacks "snyk"
check "pr-refresh is asked first, with --rerun-flaky" called "refresh --rerun-flaky 11"
check "it could not fix it: the label" called "issues/11/labels -f labels[]=needs-agent"
check "one comment naming the failed checks" called "failed: bot-server-gate (gate), core-tests (engine)"
check "that says auto-merge is still on" called "Auto-merge is still on"
check "and has the marker" called "<!-- pr-shepherd:red:0000000000000000000000000000000000000011 -->"
check "WAKE 11" test "${OUT##*$'\n'}" == "WAKE 11"
shep --once
check "the same commit again: reported, not asked again" has "11 RED failed:"
check "one comment still" test "$(count_calls issues/11/comments)" == 1
check "pr-refresh ran once" test "$(count_calls 'refresh --rerun-flaky 11')" == 1
check "QUIET the second time" test "${OUT##*$'\n'}" == QUIET

# A flaky failure: pr-refresh re-runs it; no label, no wake, not asked again at once.
fresh
world '[{"n":12,"auto":true,"committed":900,"updated":900,"contexts":'"$CI_RED"'}]'
echo "RERAN 12 (Majik.X.Flaky)" >"$FAKE_GH/refresh-12"
shep --once
check "a known flaky failure is REFRESHED by pr-refresh" has "12 REFRESHED"
check "no label" uncalled "labels"
check "QUIET" test "${OUT##*$'\n'}" == QUIET
now_is $((NOW + 60))
shep --once
check "a minute later it is not run again" has "12 RED failed: bot-server-gate (gate), core-tests (engine) (pr-refresh ran 60 s ago)"
now_is $((NOW + 100))
shep --once
check "nor" test "$(count_calls 'refresh --rerun-flaky 12')" == 1
now_is $((NOW + 400))
shep --once
check "after 5 minutes still red: asked again" test "$(count_calls 'refresh --rerun-flaky 12')" == 2
now_is $((NOW + 800))
shep --once
now_is $((NOW + 1200))
shep --once
check "three tries and no more" test "$(count_calls 'refresh --rerun-flaky 12')" == 3
check "then the label: still red after three tries" called "still red after pr-refresh.sh ran 3 times"
check "and WAKE" test "${OUT##*$'\n'}" == "WAKE 12"
now_is 1800000000

# A label already there: an agent has it.
fresh
world '[{"n":13,"auto":true,"labels":["needs-agent"],"committed":900,"updated":900,"contexts":'"$CI_RED"'}]'
shep --once
check "a pull request with needs-agent is the agent's" has "13 NEEDS-AGENT (labelled needs-agent"
check "nothing is run or written" test ! -s "$FAKE_GH/calls"

# ---- CONFLICT and DROPPED --------------------------------------------------------------

fresh
world '[{"n":14,"auto":true,"mergeable":"CONFLICTING","mss":"DIRTY","committed":900,"updated":900,"contexts":[]}]'
echo "REFRESHED 14" >"$FAKE_GH/refresh-14"
shep --once
check "a conflict is handed to pr-refresh" called "refresh --rerun-flaky 14"
check "REFRESHED when it merged main" has "14 REFRESHED"
check "no label then" uncalled "labels"
fresh
world '[{"n":14,"auto":true,"mergeable":"CONFLICTING","mss":"DIRTY","committed":900,"updated":900,"contexts":[]}]'
echo "NEEDS-AGENT 14 conflicts in Majik.Core/Source.cs" >"$FAKE_GH/refresh-14"
shep --once
check "a source conflict pr-refresh cannot merge: the label" called "issues/14/labels"
check "with the reason" called "pr-refresh.sh could not bring it up to date: conflicts in Majik.Core/Source.cs"
check "WAKE 14" test "${OUT##*$'\n'}" == "WAKE 14"
fresh
world '[{"n":14,"labels":["shepherd"],"mergeable":"UNKNOWN","mss":"DIRTY","committed":900,"updated":900,"contexts":[]}]'
echo "REFRESHED 14" >"$FAKE_GH/refresh-14"
shep --once
check "mergeStateStatus DIRTY alone is a conflict" has "14 REFRESHED"

# Dropped from the queue: auto-merge is cleared; the removal event says why.
fresh
world '[{"n":15,"event":["REMOVED","CI_FAILURE",300],"committed":9000,"updated":9000,"contexts":'"$CI_GREEN"'}]'
echo "SKIPPED 15 (up to date with main; re-enqueued)" >"$FAKE_GH/refresh-15"
shep --once
check "dropped for a failed check and not queued again: pr-refresh" called "refresh --rerun-flaky 15"
check "REFRESHED when it re-enqueued" has "15 REFRESHED"
check "no label" uncalled "labels"
fresh
world '[{"n":15,"event":["REMOVED","CI_FAILURE",20],"committed":9000,"updated":9000,"contexts":'"$CI_GREEN"'}]'
shep --once
check "a queue entry that cleared 20 s ago is rechecked, not called a drop" has "15 WAITING (left the queue 20 s ago"
check "pr-refresh is not run" uncalled "refresh"
fresh
world '[{"n":15,"event":["REMOVED","MANUAL",300],"committed":9000,"updated":9000,"contexts":'"$CI_GREEN"'}]'
shep --once
check "taken out by a person: left alone" test "$OUT" == QUIET
fresh
world '[{"n":15,"event":["REMOVED","CI_FAILURE",90000],"committed":9000,"updated":9000,"contexts":'"$CI_GREEN"'}]'
shep --once
check "a drop more than 6 hours old: left alone" test "$OUT" == QUIET
fresh
world '[{"n":15,"event":["REMOVED","MERGE_CONFLICT",300],"committed":9000,"updated":9000,"contexts":'"$CI_GREEN"'}]'
echo "NEEDS-AGENT 15 failed in the merge queue: Majik.X.Y" >"$FAKE_GH/refresh-15"
shep --once
check "dropped and pr-refresh answers NEEDS-AGENT: the label" called "issues/15/labels"
check "with its reason" called "failed in the merge queue: Majik.X.Y"
fresh
world '[{"n":15,"event":["REMOVED","CI_TIMEOUT",300],"committed":9000,"updated":9000,"contexts":'"$CI_GREEN"'}]'
echo "REFRESHED 15 (re-enqueue failed, see /x)" >"$FAKE_GH/refresh-15"
shep --once
check "pr-refresh could not re-enqueue: the label" called "issues/15/labels"

# ---- who is looked at -------------------------------------------------------------------

fresh
world '[{"n":16,"draft":true,"auto":true,"contexts":'"$CI_RED"'},{"n":17,"queue":true,"contexts":'"$CI_GREEN"'}]'
shep --once
check "a draft is not watched" lacks "16 "
check "the others are" has "17 MERGING"
fresh
world '[{"n":18,"auto":true,"contexts":'"$CI_RUNNING"',"committed":900,"updated":900},{"n":19,"auto":true,"contexts":'"$CI_RUNNING"',"committed":900,"updated":900}]'
shep --once 19
check "named pull requests limit the pass" lacks "18 "
check "the one named is read" has "19 WAITING"
shep --once 20
check "a number that is not open is GONE (merged or closed)" has "20 GONE (not open)"

# ---- dry run --------------------------------------------------------------------------------

fresh
world '[{"n":21,"auto":true,"committed":900,"updated":900,"contexts":'"$CI_RED"'},{"n":22,"auto":true,"mergeable":"CONFLICTING","committed":900,"updated":900,"contexts":[]},{"n":23,"auto":true,"committed":900,"updated":900,"contexts":[]}]'
shep --once --dry-run
check "a dry run says what it would do for a red pull request" has "would run pr-refresh.sh --rerun-flaky 21"
check "for a conflict" has "22 CONFLICT"
check "for CI that never started" has "would label needs-agent and comment: CI never started"
check "writes nothing" test ! -s "$FAKE_GH/calls"
check "and records nothing" test ! -e "$T/state"
check "it prints a wake line" test "${OUT##*$'\n'}" == "WAKE 23"

# ---- loop, rate limit, errors ------------------------------------------------------------------

fresh
world '[{"n":24,"auto":true,"committed":900,"updated":900,"contexts":'"$CI_RUNNING"'}]'
cp "$FAKE_GH/graphql.json" "$FAKE_GH/seq/1"
cp "$FAKE_GH/graphql.json" "$FAKE_GH/seq/2"
world '[{"n":24,"auto":true,"committed":900,"updated":900,"contexts":'"$CI_NO_BUILD_TEST"'},{"n":25,"auto":true,"committed":900,"updated":900,"contexts":[]}]'
cp "$FAKE_GH/graphql.json" "$FAKE_GH/seq/3"
shep --loop --interval 120
check "a loop keeps running until a pull request needs an agent" test "$CODE" == 0
check "three passes" test "$(cat "$FAKE_GH/graphql-count")" == 3
check "WAKE is the last line" test "${OUT##*$'\n'}" == "WAKE 25"
check "an unchanged line is not printed again" test "$(grep -c '^24 WAITING (running' <<<"$OUT")" == 1
check "it waits the interval between passes" test "$(grep -c '^120$' "$FAKE_GH/sleeps")" == 2
check "(a loop pass reads the pull requests once)" test "$(cat "$FAKE_GH/graphql-count")" == 3

fresh
echo "ERROR gh: GraphQL: You have exceeded a secondary rate limit" >"$FAKE_GH/seq/1"
echo "ERROR gh: GraphQL: You have exceeded a secondary rate limit" >"$FAKE_GH/seq/2"
world '[{"n":26,"auto":true,"committed":900,"updated":900,"contexts":[]}]'
shep --loop
check "a rate limit is waited out: 60 s, then 120 s, never retried at once" test "$(head -2 "$FAKE_GH/sleeps" | paste -sd' ' -)" == "60 120"
check "and the loop carries on afterwards" has "26 NO-CI"
check "ending with WAKE" test "${OUT##*$'\n'}" == "WAKE 26"

fresh
echo "ERROR gh: GraphQL: You have exceeded a secondary rate limit" >"$FAKE_GH/seq/1"
shep --once
check "--once on a rate limit exits 3" test "$CODE" == 3

fresh
echo '{"errors":[{"message":"API rate limit exceeded"}]}' >"$FAKE_GH/graphql.json"
shep --once
check "an answer that is only a rate-limit error exits 3 as a rate limit" test "$CODE" == 3
check "without waiting or retrying" test "$(cat "$FAKE_GH/graphql-count")" == 1
fresh
echo '{"errors":[{"message":"boom"}]}' >"$FAKE_GH/graphql.json"
shep --once
check "an answer that is only an error exits 3 and says what" test "$CODE" == 3
check "(the message is shown)" grep -q boom "$T/stderr"

fresh
for n in 1 2 3; do echo "ERROR gh: HTTP 502 Bad Gateway" >"$FAKE_GH/seq/$n"; done
shep --loop
check "three failed reads in a row end a loop with 3" test "$CODE" == 3
check "after waiting the interval between them" test "$(paste -sd' ' "$FAKE_GH/sleeps")" == "90 90"
check "no WAKE" lacks "WAKE"

fresh
shep --loop --interval 30
check "an interval under 90 s is refused" test "$CODE" == 2
fresh
shep --bogus
check "so is an unknown option" test "$CODE" == 2

# The script is a script: executable, LF, no tab in the middle of a bash line it
# relies on.
check "no CR in the script" test "$(tr -cd '\r' <"$here/pr-shepherd.sh" | wc -c)" -eq 0
if command -v shellcheck >/dev/null; then
    # A failure prints what shellcheck found, so a red CI run says what is wrong.
    if findings=$(shellcheck "$here/pr-shepherd.sh" "$here/pr-shepherd.tests.sh" 2>&1); then
        echo "ok   shellcheck is clean"
    else
        echo "FAIL shellcheck is clean"
        echo "$findings"
        failures=$((failures + 1))
    fi
fi

if ((failures)); then
    echo "pr-shepherd: $failures check(s) failed"
    exit 1
fi
echo "pr-shepherd: every check passed"
