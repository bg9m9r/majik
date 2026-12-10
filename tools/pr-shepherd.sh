#!/usr/bin/env bash
# Watches the open pull requests so that no session has to (#5369). One GraphQL
# call a pass reads every open pull request; the script then labels the ones that
# need an agent, hands the ones that only need bringing up to date to
# tools/pr-refresh.sh, and says nothing else. Git Bash; needs gh and python (and
# whatever pr-refresh.sh needs, for the refreshes).
#
#   tools/pr-shepherd.sh [--once] [--dry-run] [--repo OWNER/NAME] [PR...]
#   tools/pr-shepherd.sh --loop [--interval SECONDS] [--dry-run] [--repo OWNER/NAME] [PR...]
#   --once        one pass, then exit (the default)
#   --loop        a pass every --interval seconds (90 or more; 90 is the default)
#                 until a pull request newly needs an agent
#   --dry-run     decides and prints; writes nothing to GitHub, runs no refresh
#   --repo        the repository read (default Majik-Gaming/majik). Refreshes
#                 always act on the repository pr-refresh.sh is checked out in.
#   PR...         limit the pass to these pull requests (drafts included)
#
# A pull request is watched when it is open, not a draft, and has auto-merge on,
# a merge queue entry or the label "shepherd" (put the label on a pull request
# that has auto-merge off but should be watched), or the queue dropped it in the
# last 6 hours (a drop clears auto-merge). The label "needs-agent" takes a pull
# request out of the watch: an agent has it; remove the label when it is done.
#
# One line per pull request on stdout: <number> <STATE> <detail>
#   MERGING     in the merge queue (read from the queue entry: GitHub clears the
#               auto-merge flag when it queues a pull request)
#   WAITING     checks running, or within the grace period of a push (90 s), or
#               left the queue less than a minute ago
#   OK          every check is green and nothing is wanted of it
#   RED         a required check failed (CI job or dco). A pull request with a
#               failed check keeps auto-merge on and never queues. Runs
#               pr-refresh.sh --rerun-flaky once (re-runs a known flaky failure,
#               rebuilds drifted tables, merges main); what it cannot fix gets
#               the label and ONE comment naming the failed checks, once for each
#               head commit
#   CONFLICT    conflicts with main, so GitHub starts no CI run: pr-refresh.sh
#   DROPPED     the merge queue removed it (failed, conflict, timeout): pr-refresh.sh
#   STUCK       green with auto-merge on, no queue entry 20 minutes after the push:
#               pr-refresh.sh (brings it up to date, sets auto-merge again); still
#               not queued after 3 tries: label and comment
#   IDLE        green, label "shepherd", auto-merge off 30 minutes after the push:
#               label and one comment (it never sets auto-merge itself)
#   NO-CI       10 minutes after the head commit (or the last update of the pull
#               request, if later) no CI job
#               or no dco check exists for it, or CI finished and build-test never
#               reported: label and a comment "CI never started for <sha>"
#   UNQUEUED    green, auto-merge off, no queue entry, no label shepherd 20 minutes
#               after the push (#173): label and one comment. It never sets
#               auto-merge itself. The label "hold" opts a pull request out.
#   UNMERGEABLE a merge queue entry in state UNMERGEABLE, seen for 3 minutes:
#               label and one comment
#   REFRESHED   pr-refresh.sh pushed, re-ran or re-enqueued it
#   NEEDS-AGENT labelled "needs-agent" (now, or earlier)
#   GONE        a PR named on the command line that is not open
#
# Exit status and the wake line:
#   --once  prints "WAKE <numbers>" when this pass added the label needs-agent to
#           at least one pull request, else "QUIET"; exits 0.
#   --loop  keeps running; exits 0 with a last line "WAKE <numbers>" when a pass
#           newly labelled a pull request. Nothing else ends it.
#   Both    exit 3 on an error it cannot get past (a query that keeps failing,
#           a rate limit that does not clear), 2 on a bad command line.
# A session starts it as `tools/pr-shepherd.sh --loop` in the background and is
# woken by its exit alone. Agents never poll GitHub themselves.
#
# The GraphQL secondary rate limit is shared by every agent on the account: one
# query a pass for all pull requests, never faster than every 90 seconds, and on
# a rate limit it waits (60 seconds at least, then longer) instead of retrying.
# Labels and comments go through the REST API, one write a second at most.
#
# It never merges, closes, force-pushes or enqueues a pull request that had no
# auto-merge; only pr-refresh.sh pushes or enqueues, by its own rules. It records
# what it did in $TMPDIR/pr-shepherd-state-<repo>: a pull request is reported once
# for each head commit, and a comment carries a hidden marker
# <!-- pr-shepherd:<kind>:<head sha> --> that is looked for in the comments read.
# Tests: tools/pr-shepherd.tests.sh (SHEPHERD_NOW, SHEPHERD_STATE, SHEPHERD_REFRESH
# and SHEPHERD_SLEEP stand in for the clock, the state file, pr-refresh.sh and sleep).
set -uo pipefail

SCRIPT_DIR=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)

DEFAULT_REPO=Majik-Gaming/majik
MIN_INTERVAL=90      # seconds between two passes, and so between two queries
GRACE=90             # after a push: auto-merge may not be registered, CI not started
NOCI_AFTER=600       # no CI run this long after the head commit: it never started
BT_AFTER=300         # CI jobs done and build-test absent this long: it never started
STUCK_AFTER=1200     # green with auto-merge on, and still no queue entry this long after the push
IDLE_AFTER=1800      # green, labelled "shepherd", auto-merge off this long after the push
UNQUEUED_AFTER=1200  # green, auto-merge off, no label, not queued this long after the push: reported
UNMERGEABLE_AFTER=180  # a queue entry in state UNMERGEABLE this long (seen on two passes): reported
DROP_GRACE=60        # the queue entry clears a little before the state flips to MERGED
DROP_MAX_AGE=21600   # a drop older than this was dealt with or left alone on purpose
RETRY_AFTER=300      # between two tries of pr-refresh.sh on the same pull request and commit
MAX_TRIES=3
KEEP_STATE=259200
NEEDS_LABEL=needs-agent
HOLD_LABEL=hold
WATCH_LABEL=shepherd
# The checks that decide whether CI ran: the jobs of ci.yml (the sharded ones
# carry a suffix) and the aggregate build-test. dco is the other required check.
# tools/pr-shepherd.tests.sh checks this against ci.yml.
CI_JOBS='core-tests|api-tests|bot-server-gate|build-test'

REFRESH=${SHEPHERD_REFRESH:-$SCRIPT_DIR/pr-refresh.sh}
SLEEP=${SHEPHERD_SLEEP:-sleep}

say() { echo "pr-shepherd: $*" >&2; }
now() { echo "${SHEPHERD_NOW:-$(date +%s)}"; }

# ---- the state file: "<key> <epoch>" per line ---------------------------------

state_put() { [[ $DRY_RUN == 1 ]] || echo "$1 $(now)" >>"$STATE"; }

state_prune() {
    [[ -f $STATE ]] || return 0
    local cutoff tmp=$STATE.$$
    cutoff=$(($(now) - KEEP_STATE))
    awk -v cutoff="$cutoff" '$2 + 0 >= cutoff' "$STATE" >"$tmp" && mv "$tmp" "$STATE"
}

# ---- the decision ---------------------------------------------------------------

# classify <json file> <PR>... — prints one line for each pull request, fields
# separated by US (\x1f):
#   PR number state detail action head-sha why auto
#   REC key            a fact to put in the state file (when this is no dry run)
# action: none | label:<kind> | refresh:<kind>, kind red, conflict, drop, noci, giveup.
classify() {
    local json=$1
    shift
    "$PYTHON" -I - "$json" "$STATE" "$(now)" "$CI_JOBS" "$GRACE|$NOCI_AFTER|$BT_AFTER|$STUCK_AFTER|$IDLE_AFTER|$DROP_GRACE|$DROP_MAX_AGE|$RETRY_AFTER|$MAX_TRIES|$NEEDS_LABEL|$WATCH_LABEL|$UNQUEUED_AFTER|$UNMERGEABLE_AFTER|$HOLD_LABEL" "$@" <<'PY'
import json, re, sys
from datetime import datetime, timezone

path, state_path, now, ci_jobs, knobs = sys.argv[1:6]
explicit = {int(a.lstrip('#')) for a in sys.argv[6:]}
now = int(now)
(grace, noci_after, bt_after, stuck_after, idle_after, drop_grace, drop_max, retry_after, max_tries,
 needs_label, watch_label, unqueued_after, unmergeable_after, hold_label) = knobs.split('|')
unqueued_after, unmergeable_after = int(unqueued_after), int(unmergeable_after)
grace, noci_after, bt_after, stuck_after, idle_after, drop_grace, drop_max, retry_after, max_tries = map(
    int, (grace, noci_after, bt_after, stuck_after, idle_after, drop_grace, drop_max, retry_after, max_tries))
US = '\x1f'
sys.stdout.reconfigure(newline='\n')

ci_re = re.compile(r'^(%s)( \(|$)' % ci_jobs)
dco_re = re.compile(r'^dco$', re.I)

state = {}
try:
    with open(state_path, encoding='utf-8') as f:
        for line in f:
            key, _, when = line.strip().partition(' ')
            if key and when.isdigit():
                state.setdefault(key, []).append(int(when))
except FileNotFoundError:
    pass

def epoch(text):
    return int(datetime.strptime(text, '%Y-%m-%dT%H:%M:%SZ').replace(tzinfo=timezone.utc).timestamp())

def clean(text):
    return re.sub(r'[\x00-\x1f]+', ' ', str(text)).strip()

def out(*fields):
    print(US.join(clean(x) for x in fields))

def short(sha):
    return sha[:7]

try:
    with open(path, encoding='utf-8') as f:
        data = json.load(f)
    prs = data['data']['repository']['pullRequests']
except (OSError, ValueError, KeyError, TypeError):
    # An answer with errors and no data: a rate limit (4) or something else (2).
    text = ''
    try:
        text = json.dumps(data.get('errors', ''))
    except (NameError, AttributeError):
        pass
    print(text or 'the answer holds no pull requests', file=sys.stderr)
    sys.exit(4 if re.search(r'rate.?limit|abuse|secondary', text, re.I) else 2)
if prs['pageInfo']['hasNextPage']:
    print('pr-shepherd: more than 50 open pull requests: only the 50 last updated are read', file=sys.stderr)

seen_numbers = set()
for pr in prs['nodes']:
    num = pr['number']
    seen_numbers.add(num)
    if explicit and num not in explicit:
        continue
    labels = {n['name'] for n in pr['labels']['nodes']}
    auto = pr['autoMergeRequest'] is not None
    queue = pr['mergeQueueEntry']
    sha = pr['headRefOid']
    commit = pr['commits']['nodes'][0]['commit'] if pr['commits']['nodes'] else None
    comments = '\n'.join(c['body'] for c in pr['comments']['nodes'])

    # The last queue event: a removal the queue made, not one a person made.
    drop_at = None
    events = pr['timelineItems']['nodes']
    if events and events[0]['__typename'] == 'RemovedFromMergeQueueEvent':
        reason = (events[0].get('reason') or '').lower()
        if any(word in reason for word in ('fail', 'conflict', 'timeout', 'timed_out')):
            drop_at = epoch(events[0]['createdAt'])
    dropped = drop_at is not None and now - drop_at <= drop_max

    watched = (not pr['isDraft']) and (auto or queue is not None or watch_label in labels or dropped)
    if explicit:
        watched = True
    # Not watched, but open and not a draft: only one thing is looked for, a green
    # pull request that nobody queued (#173). Labels needs-agent and hold opt out.
    # A pull request taken out of the queue by a person, or dropped long ago, was
    # left alone on purpose.
    removed_before = bool(events) and events[0]['__typename'] == 'RemovedFromMergeQueueEvent'
    probe = (not watched and not pr['isDraft'] and not removed_before
             and needs_label not in labels and hold_label not in labels)
    if not watched and not probe:
        continue

    def done(kind):
        return ('<!-- pr-shepherd:%s:%s -->' % (kind, sha)) in comments or ('labelled:%s:%d:%s' % (kind, num, sha)) in state

    def tries(kind, extra=''):
        key = 'try:%s:%d:%s%s' % (kind, num, sha, extra)
        return len(state.get(key, [])), max(state.get(key, [0]))

    def result(state_word, detail, action='none', why=''):
        out('PR', num, state_word, detail, action, sha, why, '1' if auto else '0')

    if pr['isDraft']:
        result('WAITING', '(draft)')
        continue
    if queue is not None:
        if str(queue['state']).upper() == 'UNMERGEABLE':
            # The queue cannot build it (a conflict with the entries ahead of it, or
            # a failed merge). It may clear on its own: report it when seen on two
            # passes at least UNMERGEABLE_AFTER seconds apart.
            key = 'unmergeable:%d:%s' % (num, sha)
            first = min(state.get(key, [now]))
            if key not in state:
                out('REC', key)
            if done('unmergeable'):
                result('UNMERGEABLE', '(reported for %s)' % short(sha))
            elif now - first >= unmergeable_after:
                result('UNMERGEABLE', 'queue entry UNMERGEABLE for %d s' % (now - first), 'label:unmergeable', 'its merge queue entry is UNMERGEABLE (%d s): the queue cannot build it with the entries ahead of it' % (now - first))
            else:
                result('UNMERGEABLE', '(queue entry UNMERGEABLE, first seen %d s ago)' % (now - first))
            continue
        result('MERGING', '(queue %s, position %s)' % (str(queue['state']).lower(), queue.get('position')))
        continue
    if needs_label in labels:
        result('NEEDS-AGENT', '(labelled %s, an agent has it)' % needs_label)
        continue

    # When the head commit reached GitHub: the commit date, or the last update of
    # the pull request (a push, auto-merge being switched on) if later: a commit
    # made earlier and pushed now is not old.
    pushed = max(epoch(commit['committedDate']), epoch(pr['updatedAt'])) if commit else now
    age = now - pushed

    contexts = {}
    rollup = commit['statusCheckRollup'] if commit else None
    for node in (rollup['contexts']['nodes'] if rollup else []):
        if not node:
            continue
        if 'name' in node:
            contexts[node['name']] = ('check', node['status'], node['conclusion'] or '')
        elif 'context' in node:
            contexts[node['context']] = ('status', node['state'], '')
    required = {n: v for n, v in contexts.items() if ci_re.match(n) or dco_re.match(n)}
    failed = sorted(n for n, (kind, status, conclusion) in required.items()
                    if (kind == 'check' and conclusion in ('FAILURE', 'TIMED_OUT', 'STARTUP_FAILURE'))
                    or (kind == 'status' and status in ('FAILURE', 'ERROR')))
    running = sorted(n for n, (kind, status, conclusion) in required.items()
                     if (kind == 'check' and status != 'COMPLETED') or (kind == 'status' and status in ('PENDING', 'EXPECTED')))
    ci_present = [n for n in required if ci_re.match(n)]
    dco_present = any(dco_re.match(n) for n in required)
    names = ', '.join(failed[:8]) + (' and %d more' % (len(failed) - 8) if len(failed) > 8 else '')

    if probe:
        green = (not failed and not running and not queue and not auto
                 and required.get('build-test', ('', '', ''))[2] == 'SUCCESS'
                 and required.get('dco', ('', '', ''))[2] in ('SUCCESS', 'SKIPPED', 'NEUTRAL'))
        if green and age >= unqueued_after:
            if done('unqueued'):
                result('UNQUEUED', '(reported for %s)' % short(sha))
            else:
                result('UNQUEUED', 'green for %d min, auto-merge off, not queued' % (age // 60), 'label:unqueued', 'it is green (%d min) but auto-merge is off and it is not in the merge queue; nobody has asked for it to merge' % (age // 60))
        continue

    if pr['mergeable'] == 'CONFLICTING' or pr['mergeStateStatus'] == 'DIRTY':
        n, last = tries('conflict')
        if done('refresh'):
            result('CONFLICT', '(reported for %s)' % short(sha))
        elif n >= max_tries:
            result('CONFLICT', 'refreshed %d times without effect' % n, 'label:refresh', 'it conflicts with main and pr-refresh.sh did not clear it')
        elif n and now - last < retry_after:
            result('CONFLICT', '(pr-refresh ran %d s ago)' % (now - last))
        else:
            result('CONFLICT', 'conflicts with main; no CI run starts', 'refresh:conflict', 'it conflicts with main')
        continue

    if failed:
        what = 'failed: ' + names
        n, last = tries('red')
        if done('red'):
            result('RED', what + ' (reported for %s)' % short(sha))
        elif n >= max_tries:
            result('RED', what, 'label:red', 'it is still red after pr-refresh.sh ran %d times: %s' % (n, names))
        elif n and now - last < retry_after:
            result('RED', what + ' (pr-refresh ran %d s ago)' % (now - last))
        else:
            result('RED', what + (' (auto-merge on)' if auto else ''), 'refresh:red', names)
        continue

    if dropped and not auto:
        if now - drop_at < drop_grace:
            result('WAITING', '(left the queue %d s ago; rechecking)' % (now - drop_at))
            continue
        extra = ':%d' % drop_at
        n, last = tries('drop', extra)
        if done('refresh'):
            result('DROPPED', '(reported for %s)' % short(sha))
        elif n >= max_tries:
            result('DROPPED', 'refreshed %d times without effect' % n, 'label:refresh', 'the merge queue dropped it and pr-refresh.sh did not get it back in')
        elif n and now - last < retry_after:
            result('DROPPED', '(pr-refresh ran %d s ago)' % (now - last))
        else:
            result('DROPPED', 'removed from the merge queue', 'refresh:drop' + extra, 'the merge queue dropped it')
        continue

    if age < grace:
        result('WAITING', '(%d s since the push; grace %d s)' % (age, grace))
        continue

    # No CI run: CI never started, or dco never did (a side workflow such as
    # submit-nuget ran and left the pull request blocked).
    if auto or watch_label in labels:
        missing = []
        if not ci_present:
            missing.append('CI')
        if not dco_present:
            missing.append('dco')
        if missing and age >= noci_after:
            if done('noci'):
                result('NO-CI', '(reported for %s)' % short(sha))
            else:
                result('NO-CI', '%s never started (%d min since the push)' % (' and '.join(missing), age // 60), 'label:noci', 'CI never started for %s (%s missing)' % (short(sha), ' and '.join(missing)))
            continue
        if missing:
            result('WAITING', '(%s not started, %d s since the push)' % (' and '.join(missing), age))
            continue
        if not running and 'build-test' not in required:
            key = 'btwait:%d:%s' % (num, sha)
            first = min(state.get(key, [now]))
            if key not in state:
                out('REC', key)
            if now - first >= bt_after:
                if done('noci'):
                    result('NO-CI', '(reported for %s)' % short(sha))
                else:
                    result('NO-CI', 'build-test never reported although the CI jobs finished', 'label:noci', 'CI never started for %s (build-test never reported although every CI job finished)' % short(sha))
                continue
            result('WAITING', '(CI jobs done, waiting for build-test, %d s)' % (now - first))
            continue

    if running:
        result('WAITING', '(running: %s)' % ', '.join(running[:4]))
    elif auto and age >= stuck_after and required.get('build-test', ('', '', ''))[2] == 'SUCCESS':
        # Green, auto-merge on and still no queue entry: GitHub queues at once, so
        # something holds it (a branch out of date, a lost event). pr-refresh.sh
        # brings it up to date and sets auto-merge again; if that does not help,
        # an agent looks.
        n, last = tries('stuck')
        if done('refresh'):
            result('STUCK', '(reported for %s)' % short(sha))
        elif n >= max_tries:
            result('STUCK', 'green for %d min, auto-merge on, never queued' % (age // 60), 'label:refresh', 'it is green with auto-merge on but was never queued (%d min), and pr-refresh.sh did not get it queued' % (age // 60))
        elif n and now - last < retry_after:
            result('STUCK', '(pr-refresh ran %d s ago)' % (now - last))
        else:
            result('STUCK', 'green for %d min, auto-merge on, never queued' % (age // 60), 'refresh:stuck', 'it is green and never queued')
    elif auto:
        result('WAITING', '(green; auto-merge on, not queued yet)')
    elif watch_label in labels and age >= idle_after and required.get('build-test', ('', '', ''))[2] == 'SUCCESS':
        # Opted in with the label, green, and nobody has set auto-merge: say so
        # once. It never sets auto-merge itself (that is a person's decision).
        if done('idle'):
            result('IDLE', '(reported for %s)' % short(sha))
        else:
            result('IDLE', 'green for %d min, auto-merge off' % (age // 60), 'label:idle', 'it is green and has the label %s, but auto-merge is off (%d min)' % (watch_label, age // 60))
    else:
        result('OK', '(green; auto-merge off)')

for num in sorted(explicit - seen_numbers):
    out('PR', num, 'GONE', '(not open)', 'none', '', '', '0')
PY
}

# ---- what is written to GitHub --------------------------------------------------

LABEL_READY=0
ensure_label() {
    [[ $LABEL_READY == 1 ]] && return 0
    gh label create "$NEEDS_LABEL" -R "$REPO" --color D93F0B \
        --description "An agent must look at this pull request (red check, unresolved conflict or CI that never started)" \
        </dev/null >/dev/null 2>&1 || true
    LABEL_READY=1
}

# label_pr <PR> <kind> <head sha> <why> <auto> — the label, then one comment with
# a hidden marker, once for each head commit and kind. Sets NOTE.
label_pr() {
    local pr=$1 kind=$2 sha=$3 why=$4 auto=$5 body
    if [[ $DRY_RUN == 1 ]]; then
        NOTE="would label $NEEDS_LABEL and comment: $why"
        WOKEN+=("$pr")
        return 0
    fi
    ensure_label
    if ! gh api -X POST "repos/$REPO/issues/$pr/labels" -f "labels[]=$NEEDS_LABEL" </dev/null >/dev/null 2>"$ERR"; then
        NOTE="could not label: $(head -c 200 "$ERR" | tr '\n' ' ')"
        return 1
    fi
    WOKEN+=("$pr")
    state_put "labelled:${kind%%:*}:$pr:$sha"
    body="<!-- pr-shepherd:${kind%%:*}:$sha -->
**needs-agent**: $why (head commit \`${sha:0:7}\`)."
    if [[ $auto == 1 ]]; then
        body+=$'\n\nAuto-merge is still on. It does not queue this pull request while it is in this state.'
    fi
    body+=$'\n\n'"Added by \`tools/pr-shepherd.sh\`; it comments once for each head commit. Remove the label \`$NEEDS_LABEL\` when an agent has taken it over."
    $SLEEP 1
    if gh api -X POST "repos/$REPO/issues/$pr/comments" -f "body=$body" </dev/null >/dev/null 2>"$ERR"; then
        NOTE="labelled $NEEDS_LABEL and commented"
    else
        NOTE="labelled $NEEDS_LABEL; the comment failed: $(head -c 200 "$ERR" | tr '\n' ' ')"
    fi
    $SLEEP 1
}

# refresh_pr <PR> <kind> <head sha> <why> <auto> — pr-refresh.sh decides: a push,
# a re-run or a re-enqueue is a REFRESHED; anything it cannot fix is labelled.
# Sets STATE_WORD and NOTE.
refresh_pr() {
    local pr=$1 kind=$2 sha=$3 why=$4 auto=$5 out line word detail key
    key=${kind%%:*}
    if [[ $DRY_RUN == 1 ]]; then
        NOTE="would run pr-refresh.sh --rerun-flaky $pr"
        return 0
    fi
    # try:<kind>:<pr>:<sha>[:<drop time>]: classify counts these (a drop's kind
    # carries the time of the drop after a colon).
    state_put "try:$key:$pr:$sha${kind#"$key"}"
    out=$("$REFRESH" --rerun-flaky "$pr" 2>"$LOGS/refresh-$pr.log" </dev/null)
    line=$(grep -E "^(REFRESHED|REGENERATED|RERAN|NEEDS-AGENT|SKIPPED|WORKFLOW-BROKEN|MERGED|CLOSED|QUEUED|DROPPED|WAITING) #?$pr( |\$)" <<<"${out//$'\r'/}" | head -1)
    word=${line%% *}
    detail=${line#"$word $pr"}
    detail=${detail# }
    local base="pr-refresh: ${line:-no answer (see $LOGS/refresh-$pr.log)}"
    NOTE=$base
    case $word in
        REFRESHED | REGENERATED | RERAN)
            if [[ $detail == *"re-enqueue failed"* ]]; then
                STATE_WORD=NEEDS-AGENT
                label_pr "$pr" refresh "$sha" "pr-refresh.sh ran but could not enqueue it: $detail" "$auto"
                NOTE="$base; $NOTE"
            else
                STATE_WORD=REFRESHED
            fi
            ;;
        SKIPPED)
            if [[ $detail == *"re-enqueued"* ]]; then
                STATE_WORD=REFRESHED
            elif [[ $detail == *"could not"* ]]; then
                :  # tried again after a while, a few times
            else
                STATE_WORD=NEEDS-AGENT
                label_pr "$pr" refresh "$sha" "pr-refresh.sh skipped it: $detail" "$auto"
                NOTE="$base; $NOTE"
            fi
            ;;
        NEEDS-AGENT | WORKFLOW-BROKEN)
            STATE_WORD=NEEDS-AGENT
            if [[ $key == red ]]; then
                label_pr "$pr" red "$sha" "a required check failed: $why; pr-refresh.sh: $detail" "$auto"
            else
                label_pr "$pr" refresh "$sha" "pr-refresh.sh could not bring it up to date: $detail" "$auto"
            fi
            NOTE="$base; $NOTE"
            ;;
        *) ;;  # nothing it could do now: tried again after a while
    esac
}

# ---- one pass ---------------------------------------------------------------------

# pass — reads, decides, acts and prints. 0 when it ran; 1 when GitHub could not
# be read (ERR holds why); 4 on a rate limit. Fills WOKEN.
pass() {
    WOKEN=()
    local owner=${REPO%/*} name=${REPO#*/}
    # shellcheck disable=SC2016  # $owner and $name are GraphQL variables, not shell ones
    gh api graphql -F owner="$owner" -F name="$name" -f query='
        query($owner: String!, $name: String!) {
          repository(owner: $owner, name: $name) {
            pullRequests(states: OPEN, first: 50, orderBy: {field: UPDATED_AT, direction: DESC}) {
              pageInfo { hasNextPage }
              nodes {
                number title headRefOid isDraft mergeable mergeStateStatus updatedAt
                labels(first: 30) { nodes { name } }
                autoMergeRequest { enabledAt }
                mergeQueueEntry { state position }
                comments(last: 20) { nodes { body } }
                timelineItems(last: 1, itemTypes: [ADDED_TO_MERGE_QUEUE_EVENT, REMOVED_FROM_MERGE_QUEUE_EVENT]) {
                  nodes { __typename ... on RemovedFromMergeQueueEvent { reason createdAt } }
                }
                commits(last: 1) { nodes { commit { oid committedDate pushedDate
                  statusCheckRollup { contexts(first: 60) { nodes {
                    ... on CheckRun { name status conclusion }
                    ... on StatusContext { context state }
                  } } } } } }
              }
            }
          }
        }' >"$JSON" 2>"$ERR" </dev/null || {
        grep -qiE 'rate limit|abuse|secondary|retry-after' "$ERR" "$JSON" && return 4
        return 1
    }
    local plan code=0
    plan=$(classify "$JSON" "${TARGETS[@]}" 2>"$ERR") || code=$?
    if ((code == 4)); then return 4; elif ((code)); then return 1; fi
    [[ ! -s $ERR ]] || cat "$ERR" >&2
    plan=${plan//$'\r'/}

    local us=$'\x1f' tag number STATE_WORD detail action sha why auto kind line NOTE
    while IFS=$us read -r tag number STATE_WORD detail action sha why auto; do
        if [[ $tag == REC ]]; then
            state_put "$number"
            continue
        fi
        [[ $tag == PR ]] || continue
        NOTE=''
        kind=${action#*:}
        case $action in
            label:*) label_pr "$number" "$kind" "$sha" "$why" "$auto" || true ;;
            refresh:*) refresh_pr "$number" "$kind" "$sha" "$why" "$auto" ;;
        esac
        line="$number $STATE_WORD $detail${NOTE:+; $NOTE}"
        # A loop prints a pull request again only when its line changed.
        if [[ $MODE == once || ${LAST[$number]-} != "$line" ]]; then echo "$line"; fi
        LAST[$number]=$line
    done <<<"$plan"
    return 0
}

# ---- main ---------------------------------------------------------------------------

usage() {
    sed -n '2,/^# The GraphQL/p' "${BASH_SOURCE[0]}" | sed '$d' | sed 's/^# \{0,1\}//' >&2
    exit 2
}

main() {
    MODE=once DRY_RUN=0 REPO=$DEFAULT_REPO
    local interval=$MIN_INTERVAL argument
    TARGETS=()
    while (($#)); do
        argument=$1
        shift
        case $argument in
            --once) MODE=once ;;
            --loop) MODE=loop ;;
            --dry-run) DRY_RUN=1 ;;
            --interval)
                if ! (($#)) || ! [[ $1 =~ ^[0-9]+$ ]] || (($1 < MIN_INTERVAL)); then
                    echo "pr-shepherd: --interval wants a number of seconds, $MIN_INTERVAL or more" >&2
                    exit 2
                fi
                interval=$1
                shift
                ;;
            --repo)
                if ! (($#)) || ! [[ $1 =~ ^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$ ]]; then usage; fi
                REPO=$1
                shift
                ;;
            -h | --help) usage ;;
            -*) usage ;;
            *) [[ ${argument#\#} =~ ^[0-9]+$ ]] || usage; TARGETS+=("${argument#\#}") ;;
        esac
    done

    PYTHON=$(command -v python || command -v python3) || { echo "pr-shepherd: python is not on PATH" >&2; exit 3; }
    command -v gh >/dev/null || { echo "pr-shepherd: gh is not on PATH" >&2; exit 3; }
    LOGS=${TMPDIR:-/tmp}/pr-shepherd-logs
    mkdir -p "$LOGS"
    STATE=${SHEPHERD_STATE:-${TMPDIR:-/tmp}/pr-shepherd-state-${REPO//\//-}}
    JSON=$(mktemp "${TMPDIR:-/tmp}/pr-shepherd.XXXXXX") ERR=$(mktemp "${TMPDIR:-/tmp}/pr-shepherd.XXXXXX")
    trap 'rm -f "$JSON" "$ERR"' EXIT
    trap 'exit 130' INT TERM
    declare -gA LAST=()
    state_prune

    local code failures=0 limited=0 wait extra
    while :; do
        pass
        code=$?
        if ((code == 0)); then
            failures=0 limited=0
            if ((${#WOKEN[@]})); then
                echo "WAKE ${WOKEN[*]}"
                exit 0
            fi
            [[ $MODE == loop ]] || { echo QUIET; exit 0; }
            $SLEEP "$interval"
            continue
        fi
        if ((code == 4)); then
            limited=$((limited + 1))
            extra=$(sed -nE 's/.*[Rr]etry-[Aa]fter:? *([0-9]+).*/\1/p' "$ERR" "$JSON" 2>/dev/null | head -1)
            wait=$((60 * (1 << (limited > 4 ? 4 : limited - 1))))
            ((${extra:-0} <= wait)) || wait=$extra
            say "rate limited; waiting $wait s"
            if [[ $MODE == once || $limited -gt 8 ]]; then
                echo "pr-shepherd: GitHub's rate limit does not clear" >&2
                exit 3
            fi
            $SLEEP "$wait"
            continue
        fi
        failures=$((failures + 1))
        say "could not read the pull requests ($failures): $(head -c 300 "$ERR" | tr '\n' ' ')"
        if [[ $MODE == once || $failures -ge 3 ]]; then
            exit 3
        fi
        $SLEEP "$interval"
    done
}

# Sourced (to try one function), it only defines.
[[ ${BASH_SOURCE[0]} != "$0" ]] || main "$@"
