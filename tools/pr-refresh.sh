#!/usr/bin/env bash
# Brings open pull requests up to date without an agent (#4925): merges main in,
# regenerates the generated files when only they conflict, re-runs known flaky
# failures and re-enqueues. Git Bash; needs git, gh, python and dotnet.
#
#   tools/pr-refresh.sh [--rerun-flaky] [--dry-run] <PR>...
#   tools/pr-refresh.sh [--dry-run] --branch <branch>...   (a branch with no PR)
#   tools/pr-refresh.sh [--dry-run] --rows-only <branch>... (what CI does, #4897)
#   tools/pr-refresh.sh --check-only <PR>...    (reads only, for watcher loops)
#
# One summary line per pull request on stdout (progress goes to stderr):
#   REFRESHED <PR>               main merged and pushed
#   REGENERATED <PR>             only generated files conflicted: rebuilt and pushed
#   RERAN <PR>                   a known flaky failure, run again
#   NEEDS-AGENT <PR> <what>      a source conflict or a real failure: branch untouched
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
    FerventChampionFactoryTests.EquipTargetingFerventChampion_OnlyAppliesWhileOnBattlefield  # 3802
    BlockEnumerationTests.Search_DoesNotChump_WhenSafe                                       # 4550
)
MAX_ATTEMPTS=3  # a flaky run that failed this often is not run or enqueued again

# The required checks of main, each with the workflow file that reports it.
REQUIRED_CHECKS=(
    build-test:.github/workflows/ci.yml
    dco:.github/workflows/dco.yml
)

# ---- the generated files ----------------------------------------------------

# What a conflicted path is: the name of its generator, "rows" for a table kept
# by hand (merged by row), or "source".
kind_of() {
    case "$1" in
        */BannedApiBaseline.tsv) echo banned ;;
        Majik.Core/CardData/Records/*.tsv) echo records ;;
        Majik.Core.Tests/Zones/zone-funnel-sites.tsv) echo zones ;;
        Majik.Core.Tests/Effects/damage-funnel-sites.tsv) echo damage ;;
        Majik.Core.Tests/Targeting/target-pool-sites.tsv) echo targets ;;
        Majik.Core.Tests/TestSupport/wall-clock-test-sites.tsv) echo wallclock ;;
        Majik.Core.Tests/CardData/CostModifierInventory.tsv) echo costs ;;
        Majik.Core/CardData/uncalled-overload-losses.tsv | \
            Majik.Core.Tests/CardData/uncalled-overload-factories.txt) echo overloads ;;
        Majik.Core.Tests/CardData/SpellTemplates/sweep-refusals.tsv) echo refusals ;;
        Majik.Core/CardData/three-seat-proofs.tsv) echo seats ;;
        # One file for each record (#4898); the old single files too, which a
        # branch from before the split still changes.
        Majik.Core.Tests/CardData/Definitions/golden/*) echo parity ;;
        Majik.Server.Tests/Snapshots/openapi/* | Majik.Server.Tests/Snapshots/openapi.v1.json) echo openapi ;;
        Majik.Core.Api.Tests/DeckCoverage/*.tsv) echo coverage ;;
        Majik.Core.Api.Tests/DeckValidation/*-validation.tsv) echo validation ;;
        Majik.Core.Api.Tests/DeckCardBehaviour/enters-trigger-inventory.tsv) echo enters ;;
        Majik.Core.Api.Tests/DeckCardBehaviour/hand-choice-inventory.tsv) echo handchoice ;;
        Majik.Core.Api.Tests/DeckCardBehaviour/sweeper-inventory.tsv) echo sweepers ;;
        Majik.Core.Api.Tests/DeckCardBehaviour/triggered-may-inventory.tsv) echo maytriggers ;;
        */BannedApiFunnels.tsv | Majik.Core.Tests/Abilities/source-zone-checks.tsv | \
            Majik.Core.Tests/CardData/SpellTemplates/NotCastableSpells.txt | \
            Majik.TestSupport/ratchet-growth.tsv | \
            Majik.TestSupport/layer-shadow-differences.tsv) echo rows ;;
        *) echo source ;;
    esac
}

# The generators in the order they run: the records and the overload losses are
# embedded in Majik.Core, so they come before everything that is built from it.
# name | switch | test project | the tests that write, comma separated | what to stage
GENERATORS='
banned|-|-|-|:(glob)*/BannedApiBaseline.tsv
records|MAJIK_UPDATE_CARD_RECORDS|Majik.Core.Api.Tests|CardRecordGuardTests.EveryCardWithADefinition_HasItsRecord_AndTheRecordIsCurrent|Majik.Core/CardData/Records
overloads|MAJIK_UPDATE_UNCALLED_OVERLOADS|Majik.Core.Tests|UncalledOverloadGuardTests.NoCardGetsLess,UncalledOverloadGuardTests.NoFactoryGains|:(glob)Majik.Core*/CardData/uncalled-overload-*
zones|MAJIK_UPDATE_ZONE_FUNNEL_SITES|Majik.Core.Tests|ZoneFunnelScanTests.NoNewSiteGoesAroundTheZoneFunnel|Majik.Core.Tests/Zones/zone-funnel-sites.tsv
damage|MAJIK_UPDATE_DAMAGE_FUNNEL_SITES|Majik.Core.Tests|DamageFunnelScanTests.NoNewSiteDealsDamageAroundTheFunnel|Majik.Core.Tests/Effects/damage-funnel-sites.tsv
targets|MAJIK_UPDATE_TARGET_POOL_SITES|Majik.Core.Tests|TargetSpecInFactoriesGuardTests.NoNewHandWrittenTargetPool|Majik.Core.Tests/Targeting/target-pool-sites.tsv
wallclock|MAJIK_UPDATE_WALL_CLOCK_SITES|Majik.Core.Tests|WallClockInTestsGuardTests.NoNewSiteWaitsOnTheWallClock|Majik.Core.Tests/TestSupport/wall-clock-test-sites.tsv
costs|MAJIK_UPDATE_COST_INVENTORY|Majik.Core.Tests|CostModifierInventoryTests.Inventory_IsCurrent|Majik.Core.Tests/CardData/CostModifierInventory.tsv
refusals|MAJIK_UPDATE_SWEEP_REFUSALS|Majik.Core.Tests|TemplateRefusalGuardTests.EveryCardWhoseBindingARefusalChanges_IsListed|Majik.Core.Tests/CardData/SpellTemplates/sweep-refusals.tsv
seats|MAJIK_UPDATE_THREE_SEAT_TABLE|Majik.Core.Tests|ThreeSeatTableTests.TheTable_IsCurrent|Majik.Core/CardData/three-seat-proofs.tsv
parity|MAJIK_REGEN_JSON_PARITY|Majik.Core.Tests|JsonCardDefToCardDefParityTests.AllEmbeddedJsonCards_Digest_MatchesGolden|Majik.Core.Tests/CardData/Definitions/golden
openapi|MAJIK_REGEN_OPENAPI|Majik.Server.Tests|OpenApiContractDriftTests.EmittedOpenApiDocument_MatchesCommittedSnapshot|Majik.Server.Tests/Snapshots/openapi
coverage|MAJIK_UPDATE_DECK_COVERAGE|Majik.Core.Api.Tests|BuiltInDeckCoverageTests.EveryBuiltInDeckCard_InARealGame|:(glob)Majik.Core.Api.Tests/DeckCoverage/*.tsv
validation|MAJIK_UPDATE_DECK_VALIDATION|Majik.Core.Api.Tests|DeckValidationTableTests.TheDecksValidationTable_IsCurrent|:(glob)Majik.Core.Api.Tests/DeckValidation/*-validation.tsv
enters|MAJIK_UPDATE_ENTERS_INVENTORY|Majik.Core.Api.Tests|EntersTriggerLookBackInventoryTests.EveryEntersAbility|Majik.Core.Api.Tests/DeckCardBehaviour/enters-trigger-inventory.tsv
handchoice|MAJIK_UPDATE_HAND_CHOICE_INVENTORY|Majik.Core.Api.Tests|HandChoiceInventoryTests.EveryYouChooseACard|Majik.Core.Api.Tests/DeckCardBehaviour/hand-choice-inventory.tsv
sweepers|MAJIK_UPDATE_SWEEPER_INVENTORY|Majik.Core.Api.Tests|SweeperInventoryInAGameTests.EveryUnqualifiedSweeper|Majik.Core.Api.Tests/DeckCardBehaviour/sweeper-inventory.tsv
maytriggers|MAJIK_UPDATE_TRIGGERED_MAY_INVENTORY|Majik.Core.Api.Tests|TriggeredMayInventoryTests.EveryTriggeredYouMay|Majik.Core.Api.Tests/DeckCardBehaviour/triggered-may-inventory.tsv
'

# regenerate <worktree> <name>... — rebuilds those files from the merged tree
# and stages them. Non-zero when a build or a generator fails.
regenerate() {
    local wt=$1 name switch project test stage out rsp=
    shift
    local wanted=" $* "

    # One MSBuild node and no build server left behind holding the worktree.
    if [[ ! -e $wt/Directory.Build.rsp ]]; then
        rsp=$wt/Directory.Build.rsp
        printf -- '-m:1\n-nodeReuse:false\n' >"$rsp"
    fi

    local status=0
    while IFS='|' read -r name switch project test stage; do
        [[ -n $name && $wanted == *" $name "* ]] || continue
        say "regenerating $name"
        if [[ $name == banned ]]; then
            (cd "$wt" && "$PYTHON" scripts/banned-api-baseline.py --update) </dev/null >>"$LOG" 2>&1 || status=1
        else
            out=$LOG.$name
            (cd "$wt" &&
                dotnet build "$project" -m:1 -nodeReuse:false &&
                env "$switch=1" tools/test-slot.sh -- dotnet test "$project" --no-build \
                    --filter "FullyQualifiedName~${test//,/|FullyQualifiedName~}") </dev/null >"$out" 2>&1 || status=1
            # A filter that matches nothing exits 0 and would keep main's file.
            grep -qE 'Passed: +[1-9]' "$out" || status=1
            cat "$out" >>"$LOG"
            rm -f "$out"
        fi
        [[ $status == 0 ]] || { say "$name failed"; break; }
        git -C "$wt" add -A -- "$stage" >>"$LOG" 2>&1 || { status=1; break; }
    done <<<"$GENERATORS"

    [[ -z $rsp ]] || rm -f "$rsp"
    return $status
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
    else
        echo "$verdict"
    fi
}

# Adds a pull request to the queue (auto-merge until its checks pass).
enqueue() {
    [[ $DRY_RUN == 0 ]] || { echo "would re-enqueue"; return; }
    if gh pr merge "$1" -R "$SLUG" --squash --auto </dev/null >>"$LOG" 2>&1; then
        echo "re-enqueued"
    else
        echo "re-enqueue failed, see $LOG"
    fi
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

# merge_main <branch> — sets MERGE (current|refreshed|regenerated|conflict|failed)
# and MERGE_WHAT.
merge_main() {
    local branch=$1 main head wt path kind conflicted
    MERGE=failed MERGE_WHAT=''
    fetch_tips "$branch" || return

    if git -C "$ROOT" merge-base --is-ancestor "$main" "$head"; then
        MERGE=current
        return
    fi

    WORK=$(mktemp -d "${TMPDIR:-/tmp}/pr-refresh.XXXXXX") ||
        { MERGE_WHAT="could not make a temporary folder"; return; }
    wt=$WORK/wt
    git -C "$ROOT" worktree add --detach "$wt" "$head" >>"$LOG" 2>&1 ||
        { MERGE_WHAT="could not make a worktree, see $LOG"; return; }

    local message=(-m "Merge branch 'main' into $branch")
    if git -C "$wt" merge --no-ff --no-commit "$main" >>"$LOG" 2>&1; then
        MERGE=refreshed
    else
        conflicted=$(git -C "$wt" -c core.quotePath=false diff --name-only --diff-filter=U)
        [[ -n $conflicted ]] || { MERGE_WHAT="git merge failed, see $LOG"; return; }

        local generators=() rows=0 source=0
        while IFS= read -r path; do
            kind=$(kind_of "$path")
            case $kind in
                source) source=1 ;;
                rows) rows=1 ;;
                *) generators+=("$kind") ;;
            esac
        done <<<"$conflicted"
        MERGE_WHAT=$(paste -sd' ' - <<<"$conflicted")
        if [[ $source == 1 ]]; then
            git -C "$wt" merge --abort >>"$LOG" 2>&1
            MERGE=conflict
            return
        fi

        # Generated files: main's side now, rebuilt from the merged tree below.
        while IFS= read -r path; do
            [[ $(kind_of "$path") != rows ]] || continue
            if git -C "$wt" cat-file -e ":3:$path" 2>/dev/null; then
                git -C "$wt" checkout --theirs -- "$path" >>"$LOG" 2>&1
                git -C "$wt" add -- "$path" >>"$LOG" 2>&1
            else
                git -C "$wt" rm -q --force -- "$path" >>"$LOG" 2>&1
            fi
        done <<<"$conflicted"
        if [[ $rows == 1 ]] && ! (cd "$wt" && "$PYTHON" scripts/merge-rows.py --resolve) >>"$LOG" 2>&1; then
            git -C "$wt" merge --abort >>"$LOG" 2>&1
            MERGE=conflict
            return
        fi
        if ((${#generators[@]})); then
            if ! regenerate "$wt" "${generators[@]}"; then
                MERGE=conflict MERGE_WHAT+=" (regeneration failed, see $LOG)"
                return
            fi
            message+=(-m "Regenerated from the merged tree: ${MERGE_WHAT}")
        fi
        [[ -z $(git -C "$wt" ls-files -u) ]] || { MERGE=conflict; return; }
        MERGE=regenerated
    fi

    git -C "$wt" commit -s "${message[@]}" >>"$LOG" 2>&1 ||
        { MERGE=failed MERGE_WHAT="could not commit, see $LOG"; return; }
    push "$wt" "$branch" ||
        { MERGE=failed MERGE_WHAT="push rejected (did the branch move?), see $LOG"; return; }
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
    merge_main "$1"
    local dry=''
    [[ $DRY_RUN == 0 ]] || dry="(dry run: nothing pushed)"
    case $MERGE in
        current) report SKIPPED "(up to date with main)" ;;
        refreshed) report REFRESHED "$dry" ;;
        regenerated) report REGENERATED "$dry" ;;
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

    # Failed for real although it already merged main: merging again fixes nothing.
    if [[ $CHECKS == real && $mergeable != CONFLICTING ]] && head_merges_main "$branch"; then
        report NEEDS-AGENT "failed: $CHECKS_WHAT"
        return
    fi

    merge_main "$branch"
    case $MERGE in
        conflict) report NEEDS-AGENT "$MERGE_WHAT" ;;
        failed) report SKIPPED "($MERGE_WHAT)" ;;
        refreshed | regenerated)
            [[ $wanted == 0 ]] || note="($(enqueue "$pr"))"
            [[ $DRY_RUN == 0 ]] || note+="(dry run: nothing pushed)"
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
                    else
                        [[ $wanted == 0 ]] || note="; $(enqueue "$pr")"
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
    RERUN_FLAKY=0 DRY_RUN=0
    local by_branch=0 check_only=0 rows_only=0 targets=() argument
    for argument in "$@"; do
        case $argument in
            --rerun-flaky) RERUN_FLAKY=1 ;;
            --dry-run) DRY_RUN=1 ;;
            --branch) by_branch=1 ;;
            --check-only) check_only=1 ;;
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
