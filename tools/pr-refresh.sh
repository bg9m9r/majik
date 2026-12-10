#!/usr/bin/env bash
# Brings open pull requests up to date without an agent (#4925): merges main in,
# regenerates every generated table from the merged tree (#5085; they drift with
# no conflict), re-runs known flaky failures and re-enqueues. Git Bash; needs
# git, gh, python and dotnet.
#
#   tools/pr-refresh.sh [--rerun-flaky] [--dry-run] <PR>...
#   tools/pr-refresh.sh [--dry-run] --branch <branch>...   (a branch with no PR)
#   tools/pr-refresh.sh [--dry-run] --rows-only <branch>... (what CI does, #4897)
#   tools/pr-refresh.sh --check-only <PR>...    (reads only, for watcher loops)
#   --regenerate      also rewrite the tables of a branch that already holds main
#                     (done without it when CI failed on generated tables only)
#   --no-regenerate   rewrite only the generated files that conflict
#
# The tables and their generators are listed in scripts/generated-tables.tsv. A
# conflicted table is first merged by row, so a ban the branch adds keeps its
# baseline rows (#5184). A regeneration is committed only when no row got worse
# (for the banned-API baselines: no member above both sides' totals) and the
# guard tests of the tables pass. It costs less when nothing drifted: the guards run first and the
# generators only when one fails (not for a conflicted table or --regenerate),
# and nothing is built when one side of a clean merge changed only documents,
# workflows or tools/.
#
# One summary line per pull request on stdout (progress goes to stderr):
#   REFRESHED <PR>               main merged and pushed
#   REGENERATED <PR>             generated files conflicted or drifted: rebuilt and pushed
#   RERAN <PR>                   a known flaky failure, run again
#   NEEDS-AGENT <PR> <what>      a source conflict, a real failure or a regeneration
#                                that is worse (with its diff): branch untouched
#   SKIPPED <PR> (reason)
#   WORKFLOW-BROKEN <PR> <file>  a required check cannot report: fix the workflow
#                                file; nothing is merged, re-run or enqueued
# --check-only prints WORKFLOW-BROKEN, SKIPPED or one of:
#   MERGED <PR>, CLOSED <PR>
#   QUEUED <PR> (state)          it has a merge queue entry (GitHub clears the
#                                auto-merge flag then: that is not a drop)
#   DROPPED <PR> (reason)        the queue removed it
#   WAITING <PR> (why)           open, not queued, not dropped
# --rows-only (.github/workflows/merge-rows.yml, after each push to main) acts
# only on a branch whose conflicts with main are all in tables .gitattributes
# gives merge=majik-rows: it merges main in by row and pushes, without checking
# the branch out or running anything of it. Needs git and python only. Prints
# REFRESHED, SKIPPED or NEEDS-AGENT (the push was refused).
# Exit code: 3 when any line is WORKFLOW-BROKEN, else 1 when any line is
# NEEDS-AGENT, else 0.
#
# It never pushes to main, never force-pushes and never merges around the queue.
# Tests: tools/pr-refresh.tests.sh
set -uo pipefail

# Tests that fail now and then for no fault of the change, as Class.Method.
# Add one only with an open issue; remove it when the issue is fixed.
FLAKY_TESTS=(
)
MAX_ATTEMPTS=3  # a flaky run that failed this often is not run or enqueued again
REFRESH_SLEEP=${REFRESH_SLEEP:-sleep}
ENQUEUE_WAIT=${ENQUEUE_WAIT:-3}  # seconds before auto-merge is read back after setting it

# The required checks of main, each with the workflow file that reports it.
REQUIRED_CHECKS=(
    build-test:.github/workflows/ci.yml
    dco:.github/workflows/dco.yml
)

# ---- the generated files ----------------------------------------------------

SCRIPT_DIR=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
TABLE_FORMAT=1

# load_tables [folder] — reads the list of the generated tables in that folder
# (scripts/, beside this script by default). SCRIPTS is the folder read, ROWS its
# rows with "|" for the tabs:
# name|path|key|judge|switch|project|write|check|also|stage|end
# Sets TABLES_PROBLEM on failure.
load_tables() {
    SCRIPTS=${1:-$SCRIPT_DIR/../scripts}
    LIST=$SCRIPTS/generated-tables.tsv
    ROWS=()
    local line tabs row stage name version width=''
    TABLES_PROBLEM="could not read scripts/generated-tables.tsv"
    while IFS= read -r line || [[ -n $line ]]; do
        line=${line%$'\r'}
        case $line in
            '') continue ;;
            "# format: $TABLE_FORMAT")
                if [[ -n $width ]]; then
                    TABLES_PROBLEM="misplaced or duplicate format line in scripts/generated-tables.tsv"
                    return 1
                fi
                width=10
                continue ;;
            '# format:'*)
                version=${line#\# format:}
                version=${version# }
                TABLES_PROBLEM="scripts/generated-tables.tsv uses format ${version:-<empty>}; this tools/pr-refresh.sh supports $TABLE_FORMAT. Use the script from the tree being refreshed."
                return 1 ;;
            \#*) continue ;;
        esac
        tabs=${line//[^$'\t']/}
        name=${line%%$'\t'*}
        # Older, unversioned trees can lack the end column. All rows use the same width.
        if [[ -z $width && ${#tabs} == 9 ]]; then width=9; fi
        width=${width:-10}
        if [[ ${#tabs} != "$width" ]]; then
            TABLES_PROBLEM="unsupported column count in scripts/generated-tables.tsv for $name. Use the script from the tree being refreshed."
            return 1
        fi
        row=${line//$'\t'/|}
        if [[ $line == *'|'* || $row == '|'* || $row == *'||'* || $row == *'|' ]]; then
            TABLES_PROBLEM="malformed row in scripts/generated-tables.tsv for $name: empty field or literal pipe"
            return 1
        fi
        if [[ $name == *[!a-zA-Z0-9_-]* ]]; then
            TABLES_PROBLEM="invalid generator name '$name' in scripts/generated-tables.tsv"
            return 1
        fi
        IFS='|' read -r _ _ _ _ _ _ _ _ _ stage _ <<<"$row"
        if [[ $stage != [12] ]]; then
            TABLES_PROBLEM="invalid stage '$stage' in scripts/generated-tables.tsv for ${row%%|*}. Use the script from the tree being refreshed."
            return 1
        fi
        ROWS+=("$row")
    done <"$LIST" || return 1
    if ((${#ROWS[@]} == 0)); then
        TABLES_PROBLEM="no rows in scripts/generated-tables.tsv"
        return 1
    fi
    TABLES_PROBLEM=''
    # Split once: classify_path runs for thousands of files.
    PATHS=() KINDS=()
    local path judge switch
    for line in "${ROWS[@]}"; do
        IFS='|' read -r name path _ judge switch _ <<<"$line"
        [[ $judge != manual ]] || continue
        [[ $switch != - ]] || name=rows
        PATHS+=("$path") KINDS+=("$name")
    done
}

table_rows() { printf '%s\n' "${ROWS[@]}"; }

# classify_path <path> — sets KIND: the name of its generator, "rows" for a table
# kept by hand (merged by row), or "source".
classify_path() {
    local i
    for i in "${!PATHS[@]}"; do
        # shellcheck disable=SC2053  # the path of the list is a pattern
        [[ $1 == ${PATHS[i]} ]] || continue
        KIND=${KINDS[i]}
        return
    done
    KIND=source
}

kind_of() { classify_path "$1"; echo "$KIND"; }

# Whether a generator may stage the path: a table, or a hand-kept listing that
# one removes stale entries from.
writable() {
    classify_path "$1"
    [[ $KIND == source ]] || return 0
    local row also
    for row in "${ROWS[@]}"; do
        IFS='|' read -r _ _ _ _ _ _ _ _ also _ <<<"$row"
        [[ $1 != "$also" ]] || return 0
    done
    return 1
}

# Every generator, and every hand-kept table that has a check.
all_generators() {
    local row name judge switch check
    for row in "${ROWS[@]}"; do
        IFS='|' read -r name _ _ judge switch _ _ check _ <<<"$row"
        [[ $judge == manual || ($switch == - && $check == -) ]] || echo "$name"
    done | sort -u
}

# only_drift <tests> — whether every one of them is a guard of a generated table.
only_drift() {
    local test class row judge switch check found
    [[ -n $1 ]] || return 1
    for test in $1; do
        class=${test%.*}
        class=${class##*.}
        found=0
        for row in "${ROWS[@]}"; do
            IFS='|' read -r _ _ _ judge switch _ _ check _ <<<"$row"
            [[ $judge != manual && $switch == MAJIK_* && ",$check," == *",$class,"* ]] || continue
            found=1
        done
        [[ $found == 1 ]] || return 1
    done
}

# test_run <worktree> <project> <filter> [VAR=value...] — builds the project and
# runs those tests in a slot. Non-zero when it fails or matches no test; sets
# REGEN_PROBLEM then.
test_run() {
    local wt=$1 project=$2 filter=$3 out=$LOG.test status=0 failed
    shift 3
    (cd "$wt" &&
        dotnet build "$project" -m:1 -nodeReuse:false &&
        env "$@" tools/test-slot.sh -- dotnet test "$project" --no-build --filter "$filter") </dev/null >"$out" 2>&1 || status=1
    # A filter that matches nothing exits 0 and would keep the file as it was.
    grep -qE 'Passed: +[1-9]' "$out" || status=1
    if [[ $status != 0 ]]; then
        failed=$(sed -nE 's/^ +Failed ([A-Za-z_][A-Za-z0-9_.+]*).*\[[^]]*\]\r?$/\1/p' "$out" | sort -u | head -6 | paste -sd' ' -)
        REGEN_PROBLEM="regeneration failed: ${failed:-$project did not build or ran no test}"
    fi
    cat "$out" >>"$LOG"
    rm -f "$out"
    return $status
}

# writers_at <stage> <names> — the requested generators routed to a test stage.
# A named switch can cover several paths, some with no writing test of their own.
writers_at() {
    local stage=$1 wanted=$2 row name judge switch at
    for row in "${ROWS[@]}"; do
        IFS='|' read -r name _ _ judge switch _ _ _ _ at _ <<<"$row"
        if [[ $at == "$stage" && $judge != manual && $switch != - && $name != banned && $wanted == *" $name "* ]]; then
            printf '%s\n' "$name"
        fi
    done | sort -u | paste -sd' ' -
}

# write_tables <worktree> <ratchet base> <stage> <names> — runs the writing tests
# of those generators, one run for each test project. Every name must match.
write_tables() {
    local wt=$1 base=$2 stage=$3 wanted=$4 project row name judge switch p write at filter switches
    local missing=$wanted matching=()
    for row in "${ROWS[@]}"; do
        IFS='|' read -r name _ _ judge switch p write _ _ at _ <<<"$row"
        [[ $at == "$stage" && $judge != manual && $switch != - && $p != - && $write != - && $wanted == *" $name "* ]] || continue
        missing=${missing/" $name "/ }
        matching+=("$row")
    done
    if [[ $missing != ' ' || ${#matching[@]} == 0 ]]; then
        REGEN_PROBLEM="regeneration failed: no writing row in scripts/generated-tables.tsv for stage $stage (missing:${missing% })"
        say "$REGEN_PROBLEM"
        return 1
    fi
    while IFS= read -r project; do
        filter='' switches=()
        for row in "${matching[@]}"; do
            IFS='|' read -r name _ _ _ switch p write _ <<<"$row"
            [[ $p == "$project" ]] || continue
            switches+=("$switch=1")
            filter+="${filter:+|}FullyQualifiedName~${write//,/|FullyQualifiedName~}"
            say "regenerating $name"
        done
        test_run "$wt" "$project" "$filter" "MAJIK_RATCHET_BASE=$base" "${switches[@]}" || return 1
    done < <(printf '%s\n' "${matching[@]}" | cut -d'|' -f6 | sort -u)
}

# check_tables <worktree> <ratchet base> <names> — the guard classes of those
# tables, with no switch set: they judge what was written and what is hand-kept.
check_tables() {
    local wt=$1 base=$2 wanted=$3 project row name p check one filter
    for project in $(table_rows | cut -d'|' -f6 | sort -u); do
        filter=''
        for row in "${ROWS[@]}"; do
            IFS='|' read -r name _ _ _ _ p _ check _ <<<"$row"
            [[ $p == "$project" && $check != - && $wanted == *" $name "* ]] || continue
            for one in ${check//,/ }; do filter+="${filter:+|}FullyQualifiedName~.$one."; done
        done
        [[ -z $filter ]] || { say "checking the tables of $project"; test_run "$wt" "$project" "$filter" "MAJIK_RATCHET_BASE=$base"; } || return 1
    done
}

# Files no table is made from: a merge in which one side changed only these has
# the inputs, and so the tables, of the other side.
no_table_input() { # no_table_input <paths, one a line>
    local path
    while IFS= read -r path; do
        case $path in
            '' | *.md | LICENSE | docs/* | .github/* | tools/*) ;;
            *) return 1 ;;
        esac
    done <<<"$1"
}

# inputs_from_one_side <worktree> <main commit> — whether that holds for HEAD
# and main. Non-zero when git cannot say.
inputs_from_one_side() {
    local base side changed
    base=$(git -C "$1" merge-base HEAD "$2") || return 1
    for side in HEAD "$2"; do
        changed=$(git -C "$1" -c core.quotePath=false diff --name-only --no-renames "$base" "$side") || return 1
        ! no_table_input "$changed" || return 0
    done
    return 1
}

# regenerate <worktree> <main commit> <name>... — rewrites those tables from the
# tree, stages them and proves the result. Sets REGEN_FILES to what changed;
# non-zero with REGEN_PROBLEM when a generator or guard fails or a row got worse.
regenerate() {
    local wt=$1 main=$2 before rsp='' status=0 path worse judged
    shift 2
    local wanted=" $* "
    REGEN_FILES='' REGEN_PROBLEM=''
    before=$(git -C "$wt" write-tree 2>>"$LOG") || { REGEN_PROBLEM="regeneration failed: the merge is not resolved"; return 1; }

    # One MSBuild node and no build server left behind holding the worktree.
    if [[ ! -e $wt/Directory.Build.rsp ]]; then
        rsp=$wt/Directory.Build.rsp
        printf -- '-m:1\n-nodeReuse:false\n' >"$rsp"
    fi

    if [[ $wanted == *" banned "* && -f $wt/scripts/banned-api-baseline.py ]]; then
        say "lowering the banned-API baselines"
        (cd "$wt" && "$PYTHON" scripts/banned-api-baseline.py --update) </dev/null >>"$LOG" 2>&1 ||
            { status=1; REGEN_PROBLEM="regeneration failed: the banned-API baseline would grow, or the build broke"; }
    fi
    # The guards compare each table with what the tree gives, so when they pass
    # there is nothing to write: half the test runs of a refresh without drift.
    local current=0
    if [[ $status == 0 && ${CHECK_FIRST:-0} == 1 ]]; then
        if check_tables "$wt" "$main" "$wanted"; then
            current=1
        else
            say "a table is not current: regenerating"
            REGEN_PROBLEM=''
        fi
    fi
    if [[ $current == 0 ]]; then
        local stage names
        for stage in 1 2; do
            [[ $status == 0 ]] || break
            names=$(writers_at "$stage" "$wanted")
            [[ -z $names ]] || write_tables "$wt" "$main" "$stage" " $names " || status=1
        done
    fi
    [[ -z $rsp ]] || rm -f "$rsp"

    # Stage the tables only: nothing else a run leaves behind is committed.
    while IFS= read -r path; do
        [[ -n $path ]] || continue
        if writable "$path"; then
            git -C "$wt" add -A -- "$path" >>"$LOG" 2>&1 || status=1
        else
            say "not staged, no table: $path"
        fi
    done < <({ git -C "$wt" -c core.quotePath=false diff --name-only "$before"
               git -C "$wt" -c core.quotePath=false ls-files --others --exclude-standard; } | sort -u)
    REGEN_FILES=$(git -C "$wt" -c core.quotePath=false diff --cached --name-only "$before")

    # Judged: what was rewritten, and what the merge made that neither side has.
    judged=$({ printf '%s\n' "$REGEN_FILES"
               comm -12 <(git -C "$wt" -c core.quotePath=false diff --cached --name-only HEAD | sort) \
                        <(git -C "$wt" -c core.quotePath=false diff --cached --name-only "$main" | sort); } | grep . | sort -u)
    if [[ $status == 0 && -n $judged ]]; then
        worse=$(cd "$wt" && "$PYTHON" "$SCRIPTS/merge-rows.py" --worse \
            "$(git -C "$wt" merge-base HEAD "$main")" HEAD "$main" <<<"$judged" 2>>"$LOG") || {
            status=1
            REGEN_PROBLEM="regeneration shows a regression: $(head -4 <<<"$worse" | tr '\t' ' ' | paste -sd';' -)"
        }
    fi
    if [[ $status == 0 && $current == 0 ]]; then
        # Majik.Core embeds some tables, so the guards run on a fresh build.
        check_tables "$wt" "$main" "$wanted" || status=1
    fi

    if [[ $status != 0 ]]; then
        REGEN_PROBLEM=${REGEN_PROBLEM:-regeneration failed}
        git -C "$wt" diff --cached "$before" >"$LOG.diff" 2>>"$LOG"
        REGEN_PROBLEM+="; diff: $LOG.diff ; log: $LOG"
        say "$REGEN_PROBLEM"
    fi
    return $status
}

# The first few of a list of files, for the summary line.
some_files() {
    local count
    count=$(grep -c . <<<"$1")
    printf '%s' "$(head -5 <<<"$1" | paste -sd' ' -)"
    ((count <= 5)) || printf ' and %s more' $((count - 5))
}

# ---- output -----------------------------------------------------------------

say() { echo "pr-refresh: $ID: $*" >&2; }

FAILED_ANY=0 BROKEN_ANY=0
report() { # report <WORD> [detail]
    [[ $1 != NEEDS-AGENT ]] || FAILED_ANY=1
    [[ $1 != WORKFLOW-BROKEN ]] || BROKEN_ANY=1
    echo "$1 $ID${2:+ $2}"
}

# ---- CI ----------------------------------------------------------------------

is_flaky() {
    local flaky
    for flaky in "${FLAKY_TESTS[@]}"; do
        [[ $1 == "$flaky" || $1 == *".$flaky" ]] && return 0
    done
    return 1
}

# The log of a job, without colour codes. gh refuses a log that has them unless
# told otherwise; an older gh has no such option.
job_log() {
    local path=repos/$SLUG/actions/jobs/$1/logs
    { gh api --allow-escape-sequences "$path" </dev/null 2>/dev/null || gh api "$path" </dev/null 2>>"$LOG"; } |
        sed $'s/\x1b\\[[0-9;]*m//g; s/\r$//'
}

# classify_run <run id> — "flaky <tests>" when every failure of the run is a
# known flaky test, else "real <what failed>".
classify_run() {
    local jobs job name conclusion log tests test counted read_count only=1 failed=()
    jobs=$(gh api "repos/$SLUG/actions/runs/$1/jobs?per_page=100" \
        -q '.jobs[] | select(.conclusion != "success" and .conclusion != "skipped") | [.id, .name, .conclusion] | @tsv') ||
        { echo "real run $1 could not be read"; return; }
    log=$(mktemp "${TMPDIR:-/tmp}/pr-refresh-job.XXXXXX")
    while IFS=$'\t' read -r job name conclusion; do
        # build-test only repeats the result of the test jobs.
        [[ -n $job && $name != build-test ]] || continue
        job_log "$job" >"$log"
        # The failed tests, without theory arguments, and how many there are by
        # the log's own summary.
        tests=$(sed -nE 's/^.*Z +Failed ([A-Za-z_][A-Za-z0-9_.+]*)(\(.*\))? \[[^]]*\]$/\1/p' "$log")
        read_count=$(grep -c . <<<"$tests")
        counted=$(sed -nE 's/^.*Z +Failed: +([0-9]+)$/\1/p' "$log" | awk '{s+=$1} END {print s+0}')
        # Something else failed too (build, crash, timeout), or a failure whose
        # name was not read.
        if [[ $conclusion != failure || -z $tests || $counted != "$read_count" ]] ||
            grep -q 'Test Run Aborted' "$log"; then
            only=0
            failed+=("$name")
        fi
        while IFS= read -r test; do
            [[ -n $test ]] || continue
            is_flaky "$test" || only=0
            failed+=("$test")
        done <<<"$tests"
    done <<<"$jobs"
    rm -f "$log"

    local what
    what=$(printf '%s\n' "${failed[@]-}" | sort -u | head -8 | paste -sd' ' -)
    if [[ $only == 1 && ${#failed[@]} -gt 0 ]]; then
        echo "flaky $what"
    else
        echo "real ${what:-run $1}"
    fi
}

# head_runs <commit> — the workflow runs on it, newest first:
# id, name, status, conclusion, attempt, workflow file.
head_runs() {
    gh api "repos/$SLUG/actions/runs?head_sha=$1&per_page=100" \
        -q '.workflow_runs | sort_by(.created_at) | reverse | .[] | [.id, .name, .status, .conclusion // "-", .run_attempt, .path] | @tsv' </dev/null
}

# broken_workflows <head commit> — the workflow files, space separated, that
# cannot report a required check on that commit: the check has no check run
# there, a run of its workflow ended as a startup failure or failed with no jobs
# (a file GitHub cannot parse; that run is named by its path), and none is still
# going. Prints nothing when none is. Non-zero when GitHub could not be read.
broken_workflows() {
    local checks runs required file path id status conclusion jobs broken pending found=()
    checks=$(gh api "repos/$SLUG/commits/$1/check-runs?per_page=100" -q '.check_runs[].name' </dev/null 2>>"$LOG") || return 1
    runs=$(head_runs "$1" 2>>"$LOG") || return 1
    for required in "${REQUIRED_CHECKS[@]}"; do
        ! grep -qxF "${required%%:*}" <<<"$checks" || continue
        file=${required#*:} broken=0 pending=0
        while IFS=$'\t' read -r id _ status conclusion _ path; do
            [[ ${path%%@*} == "$file" ]] || continue
            if [[ $status != completed ]]; then
                pending=1
            elif [[ $conclusion == startup_failure ]]; then
                broken=1
            elif [[ $conclusion == failure ]]; then
                jobs=$(gh api "repos/$SLUG/actions/runs/$id/jobs?per_page=1" -q .total_count </dev/null 2>>"$LOG") || return 1
                [[ $jobs != 0 ]] || broken=1
            fi
        done <<<"$runs"
        [[ $broken == 0 || $pending == 1 ]] || found+=("$file")
    done
    echo "${found[*]-}"
}

# Sets CHECKS (ok|pending|flaky|real|cancelled), CHECKS_WHAT and RERUN_IDS from
# the CI and DCO runs of a commit.
head_checks() {
    local runs id name status conclusion attempt verdict seen=" "
    CHECKS=ok CHECKS_WHAT='' RERUN_IDS=()
    runs=$(head_runs "$1") || { CHECKS=pending; return; }
    local pending=0 real='' flaky='' cancelled=0
    while IFS=$'\t' read -r id name status conclusion attempt _; do
        [[ $name == CI || $name == DCO ]] || continue
        [[ $seen != *" $name "* ]] || continue  # the newest of each
        seen+="$name "
        if [[ $status != completed ]]; then
            pending=1
        elif [[ $conclusion == cancelled ]]; then
            cancelled=1
        elif [[ $conclusion != success && $conclusion != skipped && $conclusion != neutral ]]; then
            verdict=$(classify_run "$id" </dev/null)
            if [[ $verdict != flaky* ]]; then
                real+=" ${verdict#real }"
            elif ((attempt >= MAX_ATTEMPTS)); then
                real+=" ${verdict#flaky } (failed $attempt times)"
            else
                flaky+=" ${verdict#flaky }"
                RERUN_IDS+=("$id")
            fi
        fi
    done <<<"$runs"

    if [[ -n $real ]]; then CHECKS=real CHECKS_WHAT=${real# }
    elif [[ $pending == 1 ]]; then CHECKS=pending
    elif [[ -n $flaky ]]; then CHECKS=flaky CHECKS_WHAT=${flaky# }
    elif [[ $cancelled == 1 ]]; then CHECKS=cancelled
    fi
}

# queue_failure <PR> <head commit time> — the verdict on the merge queue run
# that last failed for this pull request, or nothing when there is none. A run
# from before the head was committed says nothing about it. The queue starts a
# new run each time, so the failed runs are counted, not a run's attempts.
queue_failure() {
    local ids count verdict
    ids=$(gh api "repos/$SLUG/actions/runs?event=merge_group&per_page=100" \
        -q "[.workflow_runs[] | select((.head_branch | startswith(\"gh-readonly-queue/main/pr-$1-\")) and (.conclusion == \"failure\" or .conclusion == \"timed_out\") and (.created_at | fromdateiso8601) > $2)] | sort_by(.created_at) | .[].id")
    [[ -n $ids ]] || return 0
    count=$(grep -c . <<<"$ids")
    verdict=$(classify_run "$(tail -n 1 <<<"$ids")" </dev/null)
    if [[ $verdict == flaky* ]] && ((count >= MAX_ATTEMPTS)); then
        echo "real ${verdict#flaky } (failed $count times)"
    elif [[ $verdict == real* ]] && only_drift "${verdict#real }"; then
        # Green alone, red merged with main: a generated table drifted (#173).
        # The tables are rebuilt from the merged tree; one that keeps failing
        # after that is a real failure.
        if ((count >= MAX_ATTEMPTS)); then
            echo "real ${verdict#real } (generated tables still failing after $count regenerations)"
        else
            echo "drift ${verdict#real }"
        fi
    else
        echo "$verdict"
    fi
}

# auto_merge_state <PR> — "<node id> <set|unset>": whether the pull request has
# auto-merge or a merge queue entry (GitHub clears the flag when it queues a
# pull request, so either counts). Non-zero when GitHub could not be read.
auto_merge_state() {
    local info
    info=$(gh api graphql -F owner="${SLUG%/*}" -F name="${SLUG#*/}" -F number="$1" -f query='
        query autoMergeCheck($owner: String!, $name: String!, $number: Int!) {
          repository(owner: $owner, name: $name) {
            pullRequest(number: $number) { id autoMergeRequest { enabledAt } mergeQueueEntry { state } }
          }
        }' -q '.data.repository.pullRequest | [.id, (if .autoMergeRequest != null or .mergeQueueEntry != null then "set" else "unset" end)] | @tsv' \
        2>>"$LOG" </dev/null) || return 1
    echo "${info//$'\t'/ }"
}

# Adds a pull request to the queue (auto-merge until its checks pass) and checks
# that it took (#173). "gh pr merge --auto" on a repository with a merge queue can
# print that the queue sets the strategy and set nothing, so the result is read
# back; while auto-merge is unset the GraphQL mutation is tried (twice). Says
# "re-enqueued" only when auto-merge or a queue entry is there.
enqueue() {
    [[ $DRY_RUN == 0 ]] || { echo "would re-enqueue"; return; }
    local try id='' status=unread
    gh pr merge "$1" -R "$SLUG" --auto </dev/null >>"$LOG" 2>&1 || true
    for try in 1 2 3; do
        $REFRESH_SLEEP "$ENQUEUE_WAIT"
        id='' status=unread
        read -r id status < <(auto_merge_state "$1") || true
        if [[ $status == set ]]; then
            echo "re-enqueued"
            return
        fi
        [[ $try == 3 || -z $id ]] && break
        gh api graphql -f id="$id" -f query='
            mutation($id: ID!) {
              enablePullRequestAutoMerge(input: {pullRequestId: $id, mergeMethod: SQUASH}) { pullRequest { number } }
            }' </dev/null >>"$LOG" 2>&1 || true
    done
    echo "re-enqueue failed, auto-merge is still $status, see $LOG"
}

# ---- the merge ---------------------------------------------------------------

remove_worktree() {
    if [[ -n $WORK ]]; then
        git -C "$ROOT" worktree remove --force "$WORK/wt" >/dev/null 2>&1 || {
            rm -rf "$WORK/wt"
            git -C "$ROOT" worktree prune >/dev/null 2>&1
        }
        rm -rf "$WORK"
        WORK=''
    fi
    git -C "$ROOT" update-ref -d "refs/pr-refresh/$$" >/dev/null 2>&1
}

push() { # push <worktree> <branch> [commit]   (never forced)
    [[ $DRY_RUN == 0 ]] || { say "dry run: not pushed"; return 0; }
    git -C "$1" push "$URL" "${3:-HEAD}:refs/heads/$2" >>"$LOG" 2>&1
}

# fetch_tips <branch> — sets the caller's main and head, or MERGE_WHAT.
fetch_tips() {
    git -C "$ROOT" fetch --no-tags "$URL" "+refs/heads/main:refs/remotes/origin/main" >>"$LOG" 2>&1 ||
        { MERGE_WHAT="could not fetch main"; return 1; }
    main=$(git -C "$ROOT" rev-parse refs/remotes/origin/main)
    git -C "$ROOT" fetch --no-tags "$URL" "+refs/heads/$1:refs/pr-refresh/$$" >>"$LOG" 2>&1 ||
        { MERGE_WHAT="could not fetch $1"; return 1; }
    head=$(git -C "$ROOT" rev-parse "refs/pr-refresh/$$")
}

# merge_main <branch> <on|off|force> — merges main and regenerates the tables (on:
# all of them after a merge; off: the conflicted ones; force: all, also when main
# is already in). Sets MERGE (current|refreshed|regenerated|conflict|failed),
# MERGE_WHAT and MERGE_FILES (what was rewritten).
merge_main() {
    local branch=$1 mode=$2 main head wt path conflicted='' behind=1
    MERGE=failed MERGE_WHAT='' MERGE_FILES=''
    fetch_tips "$branch" || return

    ! git -C "$ROOT" merge-base --is-ancestor "$main" "$head" || behind=0
    if [[ $behind == 0 && $mode != force ]]; then
        MERGE=current
        return
    fi

    WORK=$(mktemp -d "${TMPDIR:-/tmp}/pr-refresh.XXXXXX") ||
        { MERGE_WHAT="could not make a temporary folder"; return; }
    wt=$WORK/wt
    git -C "$ROOT" worktree add --detach "$wt" "$head" >>"$LOG" 2>&1 ||
        { MERGE_WHAT="could not make a worktree, see $LOG"; return; }

    local clean=1
    if [[ $behind == 1 ]] && ! git -C "$wt" merge --no-ff --no-commit "$main" >>"$LOG" 2>&1; then
        clean=0
        conflicted=$(git -C "$wt" -c core.quotePath=false diff --name-only --diff-filter=U)
        [[ -n $conflicted ]] || { MERGE_WHAT="git merge failed, see $LOG"; return; }
    fi

    # The merged tree's own list, so that a table this branch adds is known.
    if [[ $'\n'$conflicted$'\n' == *$'\nscripts/generated-tables.tsv\n'* ]]; then
        MERGE=conflict MERGE_WHAT=$(paste -sd' ' - <<<"$conflicted")
        return
    fi
    if ! load_tables "$wt/scripts"; then
        MERGE=conflict MERGE_WHAT=$TABLES_PROBLEM
        return
    fi

    local generators=() source=0
    if [[ $clean == 0 ]]; then
        while IFS= read -r path; do
            classify_path "$path"
            case $KIND in
                source) source=1 ;;
                rows) ;;
                *) generators+=("$KIND") ;;
            esac
        done <<<"$conflicted"
        MERGE_WHAT=$(paste -sd' ' - <<<"$conflicted")
        if [[ $source == 1 ]]; then
            git -C "$wt" merge --abort >>"$LOG" 2>&1
            MERGE=conflict
            return
        fi

        # Row by row first, so that a row only one side added or lowered stays:
        # the baseline rows of a ban this branch adds are nowhere else (#5184).
        (cd "$wt" && "$PYTHON" scripts/merge-rows.py --resolve) >>"$LOG" 2>&1
        # What is left has a row both sides changed. A hand-kept table needs an
        # agent; a generated file takes main's side and is rebuilt below.
        while IFS= read -r path; do
            [[ -n $path ]] || continue
            classify_path "$path"
            if [[ $KIND == rows ]]; then
                git -C "$wt" merge --abort >>"$LOG" 2>&1
                MERGE=conflict
                return
            fi
            if git -C "$wt" cat-file -e ":3:$path" 2>/dev/null; then
                git -C "$wt" checkout --theirs -- "$path" >>"$LOG" 2>&1
                git -C "$wt" add -- "$path" >>"$LOG" 2>&1
            else
                git -C "$wt" rm -q --force -- "$path" >>"$LOG" 2>&1
            fi
        done < <(git -C "$wt" -c core.quotePath=false diff --name-only --diff-filter=U)
    fi

    # A generated file that conflicted holds a mix of two sides, so it has to be
    # written; otherwise the guards are asked first. A forced run always writes.
    CHECK_FIRST=0
    [[ $mode != on || ${#generators[@]} != 0 ]] || CHECK_FIRST=1
    if [[ $mode == on && $clean == 1 ]] && inputs_from_one_side "$wt" "$main"; then
        say "one side changed no input of a table: nothing to regenerate"
    elif [[ $mode != off ]]; then
        generators=($(all_generators))
    fi
    if ((${#generators[@]})); then
        if ! regenerate "$wt" "$main" "${generators[@]}"; then
            MERGE=conflict MERGE_WHAT+="${MERGE_WHAT:+ }($REGEN_PROBLEM)"
            return
        fi
        MERGE_FILES=$REGEN_FILES
    fi
    [[ -z $(git -C "$wt" ls-files -u) ]] || { MERGE=conflict; return; }
    if [[ $behind == 0 && -z $MERGE_FILES ]]; then
        MERGE=current
        return
    fi

    local message=(-m "Regenerate the generated tables")
    [[ $behind == 0 ]] || message=(-m "Merge branch 'main' into $branch")
    local rewritten
    rewritten=$({ [[ $clean == 1 ]] || printf '%s\n' "$conflicted"; printf '%s\n' "$MERGE_FILES"; } | grep . | sort -u)
    [[ -z $rewritten ]] ||
        message+=(-m "Regenerated from the merged tree (tools/pr-refresh.sh):"$'\n'"$(head -60 <<<"$rewritten")")
    git -C "$wt" commit -s "${message[@]}" >>"$LOG" 2>&1 ||
        { MERGE=failed MERGE_WHAT="could not commit, see $LOG"; return; }
    push "$wt" "$branch" ||
        { MERGE=failed MERGE_WHAT="push rejected (did the branch move?), see $LOG"; return; }
    MERGE=refreshed
    [[ $clean == 1 && -z $MERGE_FILES ]] || MERGE=regenerated
    [[ -z $MERGE_FILES ]] || say "rewrote: $(paste -sd' ' - <<<"$MERGE_FILES")"
}

# Whether the branch head is itself a merge of main: a refresh already tried.
head_merges_main() {
    local second
    git -C "$ROOT" fetch --no-tags "$URL" "+refs/heads/main:refs/remotes/origin/main" "+refs/heads/$1:refs/pr-refresh/$$" >>"$LOG" 2>&1 || return 1
    second=$(git -C "$ROOT" rev-parse -q --verify "refs/pr-refresh/$$^2") || return 1
    git -C "$ROOT" merge-base --is-ancestor "$second" refs/remotes/origin/main
}

protected_branch() {
    [[ $1 == main || $1 == master || $1 == refs/* || $1 == gh-readonly-queue/* ]]
}

# ---- one pull request ----------------------------------------------------------

refresh_branch() {
    if protected_branch "$1"; then report SKIPPED "($1 is never pushed to)"; return; fi
    merge_main "$1" "$REGEN"
    local dry=''
    [[ $DRY_RUN == 0 ]] || dry="(dry run: nothing pushed)"
    case $MERGE in
        current) report SKIPPED "(up to date with main)" ;;
        refreshed) report REFRESHED "$dry" ;;
        regenerated) report REGENERATED "$dry${MERGE_FILES:+(rewrote $(some_files "$MERGE_FILES"))}" ;;
        conflict) report NEEDS-AGENT "$MERGE_WHAT" ;;
        failed) report SKIPPED "($MERGE_WHAT)" ;;
    esac
}

# The rows-only merge (#4897). It works on git objects alone (git merge-tree):
# the branch is never checked out, and the attributes and the merge driver are
# those of this checkout (main's in CI), so nothing of the branch is run.
refresh_rows() {
    local branch=$1 main head status=0 conflicted path outside='' files tree who commit dry=''
    if protected_branch "$branch"; then report SKIPPED "($branch is never pushed to)"; return; fi
    fetch_tips "$branch" || { report SKIPPED "($MERGE_WHAT)"; return; }
    ! git -C "$ROOT" merge-base --is-ancestor "$main" "$head" || { report SKIPPED "(up to date with main)"; return; }

    # What GitHub sees: a text merge, whatever driver this clone has installed.
    conflicted=$(git -C "$ROOT" -c core.quotePath=false -c merge.majik-rows.driver='git merge-file %A %O %B'         merge-tree --write-tree --name-only --no-messages "$head" "$main" 2>>"$LOG") || status=$?
    ((status != 0)) || { report SKIPPED "(no conflict with main)"; return; }
    ((status == 1)) || { report SKIPPED "(git merge-tree failed, see $LOG)"; return; }
    conflicted=$(tail -n +2 <<<"$conflicted")  # the first line is the tree

    while IFS= read -r path; do
        [[ $(git -C "$ROOT" -c core.quotePath=false check-attr merge -- "$path") == *": merge: majik-rows" ]] ||
            outside+=" $path"
    done <<<"$conflicted"
    [[ -z $outside ]] || { report SKIPPED "(conflicts outside the generated tables:$outside)"; return; }
    files=$(paste -sd' ' - <<<"$conflicted")

    # The paths go through the environment: Git Bash would rewrite them inside -c.
    tree=$(MAJIK_PYTHON=$PYTHON MAJIK_ROWS=$ROOT/scripts/merge-rows.py git -C "$ROOT"         -c merge.majik-rows.driver='"$MAJIK_PYTHON" -I "$MAJIK_ROWS" %O %A %B %P'         merge-tree --write-tree --no-messages "$head" "$main" 2>>"$LOG") ||
        { report SKIPPED "(both sides changed a row, run tools/pr-refresh.sh locally: $files)"; return; }

    who=$(git -C "$ROOT" var GIT_COMMITTER_IDENT) &&
        commit=$(git -C "$ROOT" commit-tree "$tree" -p "$head" -p "$main" -m "Merge branch 'main' into $branch"             -m "Generated tables merged row by row: $files" -m "Signed-off-by: ${who%>*}>" 2>>"$LOG") ||
        { report NEEDS-AGENT "could not commit, see $LOG"; return; }

    [[ $DRY_RUN == 0 ]] || dry="(dry run: nothing pushed)"
    if push "$ROOT" "$branch" "$commit"; then
        report REFRESHED "(rows merged: $files)${dry:+ $dry}"
    elif [[ $(git -C "$ROOT" ls-remote "$URL" "refs/heads/$branch" 2>>"$LOG" | cut -f1) != "$head" ]]; then
        report SKIPPED "(the branch moved while merging)"
    else
        tail -n 5 "$LOG" >&2  # the only copy of the reason on a CI runner
        report NEEDS-AGENT "push refused, see $LOG"
    fi
}

# read_pr <PR> — sets the caller's state, fork, base, branch, oid, mergeable,
# queue (the state of its merge queue entry, "-" when it has none), auto and
# last (why the queue last removed it, "-" when it was not removed since).
read_pr() {
    local info
    info=$(gh api graphql -F owner="${SLUG%/*}" -F name="${SLUG#*/}" -F number="$1" -f query='
        query($owner: String!, $name: String!, $number: Int!) {
          repository(owner: $owner, name: $name) {
            pullRequest(number: $number) {
              state isCrossRepository baseRefName headRefName headRefOid mergeable
              mergeQueueEntry { state }
              autoMergeRequest { enabledAt }
              timelineItems(last: 1, itemTypes: [ADDED_TO_MERGE_QUEUE_EVENT, REMOVED_FROM_MERGE_QUEUE_EVENT]) {
                nodes { __typename ... on RemovedFromMergeQueueEvent { reason } }
              }
            }
          }
        }' -q '.data.repository.pullRequest | [.state, .isCrossRepository, .baseRefName, .headRefName, .headRefOid,
            .mergeable, (.mergeQueueEntry.state // "-"), (.autoMergeRequest != null),
            (.timelineItems.nodes[0] | if . == null or .__typename == "AddedToMergeQueueEvent" then "-" else (.reason // "unknown") end)] | @tsv' 2>>"$LOG") ||
        return 1
    IFS=$'\t' read -r state fork base branch oid mergeable queue auto last <<<"$info"
}

# Dropped by the queue, not taken out by hand. Only the queue's own reasons
# count: a reason not known here must not undo a person's removal.
queue_dropped() { # queue_dropped <removal reason>
    case ${1,,} in
        *fail* | *conflict* | *timeout* | *timed_out*) return 0 ;;
    esac
    return 1
}

check_pr() {
    local state fork base branch oid mergeable queue auto last broken
    read_pr "$1" || { report SKIPPED "(could not read the pull request, see $LOG)"; return; }
    [[ $state == OPEN ]] || { report "$state"; return; }
    [[ $queue == - ]] || { report QUEUED "(${queue,,})"; return; }
    broken=$(broken_workflows "$oid") || { report SKIPPED "(could not read its checks, see $LOG)"; return; }
    if [[ -n $broken ]]; then report WORKFLOW-BROKEN "$broken"
    elif [[ $auto == true ]]; then report WAITING "(auto-merge on)"
    elif queue_dropped "$last"; then report DROPPED "(${last,,})"
    else report WAITING "(not queued, auto-merge off)"
    fi
}

refresh_pr() {
    local pr=$1 state fork base branch oid mergeable queue auto last broken
    read_pr "$pr" || { report SKIPPED "(could not read the pull request, see $LOG)"; return; }

    [[ $state == OPEN ]] || { report SKIPPED "(${state,,})"; return; }
    [[ $fork == false ]] || { report SKIPPED "(from a fork)"; return; }
    [[ $base == main ]] || { report SKIPPED "(base is $base, not main)"; return; }
    ! protected_branch "$branch" || { report SKIPPED "($branch is never pushed to)"; return; }
    [[ $queue == - ]] || { report SKIPPED "(in the merge queue)"; return; }

    # No merge, re-run or enqueue can make a broken workflow file report. If
    # GitHub cannot be read here, carry on as before.
    broken=$(broken_workflows "$oid") || broken=''
    [[ -z $broken ]] || { report WORKFLOW-BROKEN "$broken"; return; }

    local dropped=0 wanted=0
    ! queue_dropped "$last" || dropped=1
    [[ $auto == false && $dropped == 0 ]] || wanted=1

    head_checks "$oid"
    local note=''
    if [[ $CHECKS == flaky && $RERUN_FLAKY == 1 && $mergeable != CONFLICTING ]]; then
        local id
        for id in "${RERUN_IDS[@]}"; do
            [[ $DRY_RUN == 1 ]] || gh run rerun "$id" --failed -R "$SLUG" </dev/null >>"$LOG" 2>&1 ||
                { report SKIPPED "(could not re-run $id, see $LOG)"; return; }
        done
        [[ $wanted == 0 ]] || note="; $(enqueue "$pr")"
        report RERAN "($CHECKS_WHAT$note)"
        return
    fi

    # A failure on generated tables alone is the script's to fix (#5085).
    local mode=$REGEN
    load_tables || { report NEEDS-AGENT "$TABLES_PROBLEM"; return; }
    if [[ $CHECKS == real && $mode != off ]] && only_drift "$CHECKS_WHAT"; then
        mode=force
    fi

    # Failed for real although it already merged main: merging again fixes nothing.
    if [[ $CHECKS == real && $mergeable != CONFLICTING && $mode != force ]] && head_merges_main "$branch"; then
        report NEEDS-AGENT "failed: $CHECKS_WHAT"
        return
    fi

    merge_main "$branch" "$mode"
    case $MERGE in
        conflict) report NEEDS-AGENT "$MERGE_WHAT" ;;
        failed) report SKIPPED "($MERGE_WHAT)" ;;
        refreshed | regenerated)
            [[ $wanted == 0 ]] || note="($(enqueue "$pr"))"
            [[ $DRY_RUN == 0 ]] || note+="(dry run: nothing pushed)"
            [[ -z $MERGE_FILES ]] || note+="(rewrote $(some_files "$MERGE_FILES"))"
            report "${MERGE^^}" "$note"
            ;;
        current)
            case $CHECKS in
                real) report NEEDS-AGENT "failed: $CHECKS_WHAT" ;;
                flaky) report SKIPPED "(known flaky failure: $CHECKS_WHAT; run with --rerun-flaky)" ;;
                cancelled) report SKIPPED "(up to date; its CI run was cancelled)" ;;
                *)
                    local verdict=''
                    [[ $dropped == 0 || $CHECKS == pending ]] ||
                        verdict=$(queue_failure "$pr" "$(git -C "$ROOT" log -1 --format=%ct "refs/pr-refresh/$$")")
                    if [[ $verdict == real* ]]; then
                        report NEEDS-AGENT "failed in the merge queue: ${verdict#real }"
                    elif [[ $verdict == flaky* ]]; then
                        report RERAN "(merge queue: ${verdict#flaky }; $(enqueue "$pr"))"
                    elif [[ $verdict == drift* ]]; then
                        # Only generated-table guards failed in the queue run: rebuild
                        # every table from the tree (main's side is merged in when it
                        # moved) and enqueue again.
                        merge_main "$branch" force
                        case $MERGE in
                            refreshed | regenerated)
                                note="($(enqueue "$pr"))"
                                [[ $DRY_RUN == 0 ]] || note+="(dry run: nothing pushed)"
                                [[ -z $MERGE_FILES ]] || note+="(rewrote $(some_files "$MERGE_FILES"))"
                                report REGENERATED "$note"
                                ;;
                            current) report RERAN "(merge queue: generated tables ${verdict#drift }; nothing to rewrite, so the neighbours in the queue drifted them; $(enqueue "$pr"))" ;;
                            conflict) report NEEDS-AGENT "${MERGE_WHAT:-regenerating the tables failed after the merge queue run failed on them}" ;;
                            *) report SKIPPED "(${MERGE_WHAT:-could not regenerate the tables})" ;;
                        esac
                    else
                        [[ $wanted == 0 ]] || note="; $(enqueue "$pr")"
                        # With --regenerate the tables were rebuilt from the tree and
                        # matched: say so rather than a bare "up to date".
                        [[ $mode != force ]] || note="; tables regenerated from the tree, nothing to rewrite$note"
                        report SKIPPED "(up to date with main$note)"
                    fi
                    ;;
            esac
            ;;
    esac
}

# ---- main ----------------------------------------------------------------------

usage() {
    sed -n '2,/^# Tests:/p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//' >&2
    exit 2
}

main() {
    RERUN_FLAKY=0 DRY_RUN=0 REGEN=on
    local by_branch=0 check_only=0 rows_only=0 targets=() argument
    for argument in "$@"; do
        case $argument in
            --rerun-flaky) RERUN_FLAKY=1 ;;
            --dry-run) DRY_RUN=1 ;;
            --branch) by_branch=1 ;;
            --check-only) check_only=1 ;;
            --regenerate) REGEN=force ;;
            --no-regenerate) REGEN=off ;;
            --rows-only) rows_only=1 ;;
            -*) usage ;;
            *) targets+=("${argument#\#}") ;;
        esac
    done
    ((${#targets[@]})) || usage
    ((by_branch + check_only + rows_only <= 1)) || usage

    ROOT=$(git -C "$(dirname "${BASH_SOURCE[0]}")" rev-parse --show-toplevel) || exit 2
    URL=$(git -C "$ROOT" remote get-url origin) || exit 2
    URL=${URL/#git@github.com:/https://github.com/}
    URL=${URL/#ssh:\/\/git@github.com\//https://github.com/}
    SLUG=${URL#*github.com/}
    SLUG=${SLUG%.git}
    PYTHON=$(command -v python || command -v python3) || { echo "pr-refresh: python is not on PATH" >&2; exit 2; }

    # Check out and commit with LF, as CI does (some generators write CRLF).
    local n=${GIT_CONFIG_COUNT:-0}
    export "GIT_CONFIG_KEY_$n=core.autocrlf" "GIT_CONFIG_VALUE_$n=input"
    export "GIT_CONFIG_KEY_$((n + 1))=core.longpaths" "GIT_CONFIG_VALUE_$((n + 1))=true"
    export GIT_CONFIG_COUNT=$((n + 2))
    export DOTNET_CLI_UI_LANGUAGE=en UseSharedCompilation=false MSBUILDDISABLENODEREUSE=1
    # A switch left in the caller's shell would make a guard write, not check.
    local left
    for left in $(compgen -e | grep -E '^MAJIK_(UPDATE|REGEN)_'); do unset "$left"; done

    local logs=${TMPDIR:-/tmp}/pr-refresh-logs
    mkdir -p "$logs"
    WORK=''
    trap remove_worktree EXIT
    trap 'exit 130' INT TERM

    for ID in "${targets[@]}"; do
        LOG=$logs/${ID//\//-}-$(date +%Y%m%d-%H%M%S).log
        : >"$LOG"
        if [[ $rows_only == 1 ]]; then
            refresh_rows "$ID"
        elif [[ $by_branch == 1 ]]; then
            refresh_branch "$ID"
        elif [[ ! $ID =~ ^[0-9]+$ ]]; then
            report SKIPPED "(not a pull request number)"
        elif [[ $check_only == 1 ]]; then
            check_pr "$ID"
        else
            refresh_pr "$ID"
        fi
        remove_worktree
    done
    ((BROKEN_ANY == 0)) || exit 3
    exit $FAILED_ANY
}

# Sourced (to try one function), it only defines.
[[ ${BASH_SOURCE[0]} != "$0" ]] || main "$@"
