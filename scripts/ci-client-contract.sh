#!/usr/bin/env bash
# Helper of the client-contract job in .github/workflows/client-contract.yml (#5371).
#
#   ci-client-contract.sh commit  <client-dir>
#       write which client commit this run builds (and its own CI state) to the step summary.
#   ci-client-contract.sh verdict <build|test> <client-dir> [log-file]
#       after a failed build or test step: say which side broke, on the log and in the step
#       summary. It never builds a second time. It tells the two cases apart from the client
#       commit's own CI result, which is already on GitHub: that CI builds and tests the same
#       client commit against engine main.
#
# Environment: CLIENT_REPO (default Majik-Gaming/majik.client), GH_TOKEN (the job's token; the
# client repository is public, so a read needs nothing more), GITHUB_STEP_SUMMARY (stdout if unset).
set -uo pipefail

CLIENT_REPO=${CLIENT_REPO:-Majik-Gaming/majik.client}
# The step summary file when there is one, else stdout.
out() { if [ -n "${GITHUB_STEP_SUMMARY:-}" ]; then cat >> "$GITHUB_STEP_SUMMARY"; else cat; fi; }

usage() { sed -n '2,13p' "$0" | sed 's/^# \{0,1\}//' >&2; exit 2; }

# "success", "failure" (or another conclusion), "pending" (not finished) or "unknown".
client_ci_state() {
    local sha=$1 row
    row=$(gh api "repos/$CLIENT_REPO/commits/$sha/check-runs?per_page=100" \
        --jq '[.check_runs[] | select(.name == "build-test")][0] | if . == null then "none" else "\(.status) \(.conclusion // "")" end' 2>/dev/null) \
        || { echo unknown; return; }
    case $row in
        "completed "*) echo "${row#completed }" ;;
        none | "") echo unknown ;;
        *) echo pending ;;
    esac
}

# The first distinct compiler or test error lines of a log, for the summary.
error_lines() {
    local log=$1
    [ -f "$log" ] || return 0
    grep -E ' error [A-Z]+[0-9]+:|^\s+Failed |\[FAIL\]' "$log" | sed -E 's/ *\[[^]]*\.csproj\]$//' | sort -u | head -n 20
}

cmd=${1:-}
phase=
case $cmd in
    commit) dir=${2:-} log= ;;
    verdict) phase=${2:-} dir=${3:-} log=${4:-} ;;
    *) usage ;;
esac
[ -d "$dir" ] || usage
sha=$(git -C "$dir" rev-parse HEAD)
short=${sha:0:9}
commit_url="https://github.com/$CLIENT_REPO/commit/$sha"
runs_url="https://github.com/$CLIENT_REPO/actions?query=branch%3Amain"
state=$(client_ci_state "$sha")

case $cmd in
    commit)
        {
            echo "Client commit under test: [\`$short\`]($commit_url), the tip of \`main\` of $CLIENT_REPO; its own CI on that commit: **$state** ([client runs]($runs_url))."
            echo
        } | out
        ;;
    verdict)
        case $phase in
            build) what="does not compile (or restore) against this engine change" ;;
            test) what="builds against this engine change, but its tests fail" ;;
            *) usage ;;
        esac
        case $state in
            success)
                title="ENGINE CHANGE BREAKS THE CLIENT: client main $short $what, and its own CI was green on that commit"
                hint="The client was fine without this change (its CI is green on $short, against engine main), so this change is what broke it. Fix the engine change, or land a client change that adapts to it first (the pull request must say its client impact)."
                ;;
            failure | cancelled | timed_out | action_required)
                title="CLIENT MAIN WAS ALREADY RED: client main $short $what, and its own CI is $state on that commit"
                hint="This may not come from this engine change. Look at the client's failing run first; if the errors below also appear there, this change is not the cause."
                ;;
            pending)
                title="CANNOT TELL YET WHICH SIDE BROKE: client main $short $what; its own CI on that commit has not finished"
                hint="Read the client's run once it finishes ($runs_url), then re-run this job."
                ;;
            *)
                title="CANNOT TELL WHICH SIDE BROKE: client main $short $what; its own CI result could not be read"
                hint="Open the client's runs ($runs_url) and compare."
                ;;
        esac
        echo "::error title=client-contract::$title"
        {
            echo "### client-contract: $title"
            echo
            echo "$hint"
            echo
            echo "Client commit: [\`$short\`]($commit_url), client runs: $runs_url. Not a required check (#5371)."
            errors=$(error_lines "$log")
            if [ -n "$errors" ]; then
                echo
                echo "First errors:"
                echo
                echo '```'
                echo "$errors"
                echo '```'
            fi
        } | out
        ;;
    *) usage ;;
esac
