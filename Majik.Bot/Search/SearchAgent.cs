using Majik.Bot.Heuristic;
using Majik.Core.Decisions;
using Majik.Bot.Combat;
using Majik.Bot.Evaluation;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;
// Aliased: importing all of Majik.Core.Combat would make BlockerDeclaration
// ambiguous with Majik.Core.Players.Agents.BlockerDeclaration (the bot's type).
using BlockLegality = Majik.Core.Combat.BlockLegality;

namespace Majik.Bot.Search;

/// <summary>
/// An <see cref="IPlayerAgent"/> for the "searched" seat in a Monte-Carlo
/// simulation. Intercepts the three combat/priority decision methods
/// (<see cref="DeclareAttackersAsync"/>, <see cref="DeclareBlockersAsync"/>,
/// <see cref="ChoosePriorityActionAsync"/>) and operates in one of two modes:
///
/// <list type="bullet">
///   <item>
///     <term>Script replay</term>
///     <description>
///       A pre-loaded queue of <see cref="SimMove"/>s answers the first
///       decisions without pausing — used to replay a tree path to a target
///       node. While the script is non-empty each decision pops the next move
///       and returns it immediately.
///     </description>
///   </item>
///   <item>
///     <term>Capture (live pause)</term>
///     <description>
///       When the script is empty the agent suspends the engine at the next
///       decision: it publishes the <see cref="SimDecision"/> (completing
///       <see cref="NextDecisionAsync"/>) and then awaits a
///       <see cref="SupplyMove"/> call from the search loop before letting
///       the engine continue.
///     </description>
///   </item>
/// </list>
///
/// All non-searched prompts (mulligan, targets, scry, …) delegate to an
/// internal <see cref="DeterministicBotAgent"/> so games still run to
/// completion.
///
/// <para>
/// NOTE — Priority enumeration (Task A3 scope): <see cref="ChoosePriorityActionAsync"/>
/// exposes a Pass-only legal set for now. Full priority move enumeration is
/// deferred to Task B1.
/// </para>
/// </summary>
public sealed class SearchAgent : IPlayerAgent, IEntryDecisionAgent
{
    Task<T> IEntryDecisionAgent.DecideEntryAsync<T>(Decision<T> decision, CancellationToken ct) =>
        EntryDecisionPolicy.AnswerAsync(this, decision, ct);

    private readonly Player _seat;

    /// <summary>
    /// Fallback for non-searched prompts (mulligan, targets, scry, …).
    /// Built over the SAME cloned player so it can inspect hand / library.
    /// </summary>
    private readonly IPlayerAgent _fallback;

    /// <summary>
    /// Pre-loaded moves that replay a known tree path without pausing.
    /// Dequeued one per intercepted decision until empty, at which point the
    /// agent switches to live-capture mode.
    /// </summary>
    private readonly Queue<SimMove> _script;

    // ── TCS pair ─────────────────────────────────────────────────────────────
    // _decisionReady uses RunContinuationsAsynchronously: prevents any await-
    // based consumer of NextDecisionAsync() from running its continuation
    // inline on the engine thread and potentially re-entering the engine
    // before it has fully suspended. EngineSimulator uses blocking GetResult(),
    // not await, so this flag does not affect the search loop's unblocking —
    // GetResult() uses a kernel wait handle that fires the moment TrySetResult
    // is called, regardless of RunContinuationsAsynchronously.
    //
    // _moveSupplied does NOT use RunContinuationsAsynchronously: when
    // EngineSimulator.AdvanceCore calls SupplyMove(), the engine's await-
    // continuation of moveTcs.Task runs INLINE on the search thread. The
    // engine advances synchronously (through completed awaits) until the next
    // DecideAsync capture, which completes the next _decisionReady TCS inline
    // and suspends at the subsequent _moveSupplied. This eliminates the thread-
    // pool dependency entirely: the search loop never needs a free pool thread
    // to unblock GetResult() — the engine drives itself forward on the search
    // thread between SupplyMove and the next WhenAny. Without this change, a
    // RunContinuationsAsynchronously _moveSupplied posts the engine continuation
    // to the pool; if all pool threads are blocked (parallel tests on 1-2 cores)
    // that continuation never runs → GetResult() deadlocks.
    //
    // Safety: inline continuation of _moveSupplied is safe because SupplyMove is
    // called from the search loop when it is NOT blocked at GetResult(). The
    // engine runs synchronously until the next _moveSupplied await, then
    // suspends cleanly. No circular inline-deadlock.
    //
    // SEQUENCING INVARIANT:
    //   _decisionReady is swapped to a fresh pending TCS BEFORE the previous one
    //   is completed. This guarantees that by the time the search-side continuation
    //   wakes and calls NextDecisionAsync() again, it reads the NEW pending task —
    //   never a stale completed one. (If we completed first and reset second the
    //   search side would race and see the already-completed task again.)

    private TaskCompletionSource<SimDecision> _decisionReady = NewAsync<SimDecision>();
    private TaskCompletionSource<SimMove> _moveSupplied = NewSync<SimMove>();

    /// <summary>
    /// TCS whose continuations are posted to the thread pool (not run inline).
    /// Used for <c>_decisionReady</c>: prevents any <c>await</c>-based consumer
    /// of <see cref="NextDecisionAsync"/> from running its continuation inline on
    /// the engine thread before the engine has fully suspended.
    /// </summary>
    private static TaskCompletionSource<T> NewAsync<T>() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// TCS whose continuations run inline on the completing thread (no
    /// <see cref="TaskCreationOptions.RunContinuationsAsynchronously"/>).
    /// Used for <c>_moveSupplied</c>: when <see cref="SupplyMove"/> calls
    /// <c>TrySetResult</c>, the engine's <c>await moveTcs.Task</c> continuation
    /// resumes synchronously on the search thread. This eliminates the
    /// thread-pool dependency that caused deadlock under pool starvation on
    /// machines with 1–2 available cores.
    /// </summary>
    private static TaskCompletionSource<T> NewSync<T>() => new();

    // ── CombatSearch topology cap (mirrors CombatSearch.TopKAttackers) ───────
    // Bound the attacker-subset enumeration to the same cap used by the
    // CombatSearch greedy pass so the legal-move list is tractable even on
    // large boards.  2^TopK = 256 max subsets.
    private const int TopKAttackers = 8;

    /// <summary>
    /// Optional rollout strategy. When non-null and the script is exhausted,
    /// decisions are forwarded to this strategy (rollout mode) rather than
    /// pausing for a <see cref="SupplyMove"/> call. Capture mode is used when
    /// this is null (original A3 behaviour).
    /// </summary>
    private readonly IBotStrategy? _rolloutStrategy;

    /// <summary>
    /// Construct a <see cref="SearchAgent"/> for the given cloned seat.
    /// The fallback is built internally; optionally supply a pre-loaded
    /// script for tree-path replay.
    /// </summary>
    public SearchAgent(Player seat, IEnumerable<SimMove>? script = null)
        : this(seat, script, rolloutStrategy: null)
    {
    }

    /// <summary>
    /// Internal constructor that also accepts a rollout strategy. Called by
    /// <see cref="EngineSimulator"/> to wire rollout mode without exposing the
    /// internal <see cref="IBotStrategy"/> type on the public API.
    /// </summary>
    internal SearchAgent(
        Player seat,
        IEnumerable<SimMove>? script,
        IBotStrategy? rolloutStrategy)
    {
        _seat = seat ?? throw new ArgumentNullException(nameof(seat));
        _fallback = new DeterministicBotAgent();
        _script = script != null ? new Queue<SimMove>(script) : new Queue<SimMove>();
        _rolloutStrategy = rolloutStrategy;
    }

    // ── Search-side API ───────────────────────────────────────────────────────

    /// <summary>
    /// Await the next decision the engine asks this seat.
    /// Returns when <see cref="DeclareAttackersAsync"/>,
    /// <see cref="DeclareBlockersAsync"/>, or
    /// <see cref="ChoosePriorityActionAsync"/> enters capture mode (script
    /// empty).
    /// </summary>
    public Task<SimDecision> NextDecisionAsync() => _decisionReady.Task;

    /// <summary>
    /// Answer the pending decision; the engine resumes and advances until the
    /// next captured decision (or game over).
    /// </summary>
    public void SupplyMove(SimMove move)
    {
        ArgumentNullException.ThrowIfNull(move);
        _moveSupplied.TrySetResult(move);
    }

    // ── Internal TCS mechanic ─────────────────────────────────────────────────

    /// <summary>
    /// Core suspend/resume handler. If the script still has moves, pops and
    /// returns immediately. If a rollout strategy is configured, delegates
    /// the decision to that strategy (plays out without pausing). Otherwise
    /// publishes the decision to the search loop and suspends until
    /// <see cref="SupplyMove"/> is called.
    ///
    /// Sequencing: the TCS pair is rotated BEFORE the previous decision TCS
    /// is completed (not after), so that by the time the search-side continuation
    /// runs and calls <see cref="NextDecisionAsync"/> again, <c>_decisionReady</c>
    /// is already pointing at a fresh pending task. This avoids the race where the
    /// search grabs the stale completed task on a tight re-loop.
    /// </summary>
    private async Task<SimMove> DecideAsync(SimDecision decision, CancellationToken ct)
    {
        if (_script.Count > 0)
        {
            // Script replay — no pause, engine continues uninterrupted.
            return _script.Dequeue();
        }

        // Rollout mode: script exhausted and a strategy was provided — use it
        // to pick a move without pausing the engine.
        if (_rolloutStrategy != null)
        {
            return PickRolloutMove(decision);
        }

        // Capture mode:
        // 1. Swap in fresh TCS FIRST (so NextDecisionAsync returns the new
        //    pending task the moment the search side re-enters the loop).
        var decisionTcs = _decisionReady;
        _decisionReady = NewAsync<SimDecision>();
        var moveTcs = NewSync<SimMove>();
        _moveSupplied = moveTcs;

        // 2. Signal the search loop with the completed decision.
        decisionTcs.TrySetResult(decision);

        // 3. Register cancellation so the engine isn't stranded when the
        //    search is abandoned.
        using var reg = ct.Register(() => moveTcs.TrySetCanceled(ct));

        // 4. Await the search loop's move reply.
        return await moveTcs.Task.ConfigureAwait(false);
    }

    /// <summary>
    /// Picks a rollout move from the decision's legal moves using the rollout
    /// strategy as a tie-breaker signal. Simply selects the first non-empty
    /// attack / non-pass move when available, mirroring the heuristic spirit
    /// of the rollout strategy without needing a full GameContext here (we don't
    /// have one at this call site). For attacker decisions, any all-out move is
    /// preferred; for blockers the first move suffices; for priority, prefer a
    /// land play (immediate mana improvement) or spell cast over passing.
    /// </summary>
    private SimMove PickRolloutMove(SimDecision decision)
    {
        return decision.Kind switch
        {
            SimDecisionKind.DeclareAttackers =>
                // Prefer all-out attack, then any attack, then pass.
                decision.LegalMoves.FirstOrDefault(m => m.IsAllOutAttack)
                ?? decision.LegalMoves.FirstOrDefault(m => !m.IsEmptyAttack)
                ?? decision.LegalMoves[0],

            SimDecisionKind.DeclareBlockers =>
                // Use greedy block (first non-empty plan) when available.
                decision.LegalMoves.FirstOrDefault(m => m.BlockPlan?.Blockers.Count > 0)
                ?? decision.LegalMoves[0],

            SimDecisionKind.Priority =>
                // Priority in rollout: always pass. Priority decisions in rollout
                // mode are handled directly in ChoosePriorityActionAsync (which
                // returns Pass without calling DecideAsync/PickRolloutMove), so
                // this arm is unreachable in normal rollout flow. It is kept as a
                // safe fallback for any future call sites.
                decision.LegalMoves.First(m => m.IsPass),

            _ => decision.LegalMoves[0]
        };
    }

    // ── Intercepted decision methods ──────────────────────────────────────────

    /// <inheritdoc/>
    public async Task<CombatPlan> DeclareAttackersAsync(
        GameContext ctx,
        IReadOnlyList<Permanent> eligibleAttackersAll,
        CancellationToken ct = default)
    {
        // Deferral animated-noncreature-as-combatant (4B) — the eligible list is
        // now Permanent-typed (animated manlands may attack). The search
        // bot's move generation + remap key off Creature.InstanceId, so it
        // searches over the real-Creature subset; an animated manland is not
        // proactively swung by the search bot in v1 (a strict degradation, NOT
        // a correctness bug — the live engine still allows it, the heuristic bot
        // swings it, and the block-side remap keys off InstanceId on any
        // Permanent). Widening the IBotStrategy / SimMove combat search to
        // Permanent attackers is a follow-up (keeps the Frozen/FB1 snapshot
        // untouched here).
        var eligibleAttackers = eligibleAttackersAll.Creatures().ToList();

        // Rollout mode short-circuit: script empty + strategy set → delegate to
        // the heuristic strategy with the live context (no pause, no TCS).
        if (_script.Count == 0 && _rolloutStrategy != null)
            return LegalAttacks.Ensure(ctx, _rolloutStrategy.PickAttackers(ctx, _seat, eligibleAttackers));

        // Build legal attacker-subset moves. Always include the empty-attack
        // move (pass) first.
        var moves = BuildAttackerMoves(ctx, eligibleAttackers);
        var decision = new SimDecision(SimDecisionKind.DeclareAttackers, moves);

        var chosen = await DecideAsync(decision, ct).ConfigureAwait(false);

        // Materialize the CombatPlan. The scripted plan may reference
        // creatures from a different sandbox (e.g., the Advance sandbox
        // that was used to generate the move list). Re-map the plan to
        // THIS sandbox's creatures via InstanceId, which is stable across
        // clones (GameStateCloner preserves InstanceId).
        var rawPlan = chosen.CombatPlan;
        if (rawPlan == null || rawPlan.Attackers.Count == 0)
            return LegalAttacks.Ensure(ctx, CombatPlan.None);

        return LegalAttacks.Ensure(ctx, RemapCombatPlan(rawPlan, eligibleAttackers, ctx));
    }

    /// <summary>
    /// Re-maps a <see cref="CombatPlan"/> from a foreign sandbox to the
    /// current sandbox by matching <see cref="Creature.InstanceId"/> against
    /// <paramref name="eligibleAttackers"/> (current-sandbox creatures) and
    /// finding the current-sandbox defender via <c>ctx.AllPlayers</c> by Id.
    /// Any attacker not found in the current sandbox (or with a foreign
    /// defender reference) is silently dropped — this is safe because the
    /// cloner preserves InstanceId so a matching attacker WILL be found if
    /// the creature is still on the battlefield.
    /// </summary>
    private static CombatPlan RemapCombatPlan(
        CombatPlan foreignPlan,
        IReadOnlyList<Permanent> eligibleAttackers,
        GameContext ctx)
    {
        // Build a lookup from InstanceId to current-sandbox creature.
        var byId = eligibleAttackers.ToDictionary(c => c.InstanceId);

        var remapped = new List<AttackerDeclaration>(foreignPlan.Attackers.Count);
        foreach (var decl in foreignPlan.Attackers)
        {
            if (!byId.TryGetValue(decl.Attacker.InstanceId, out var localAttacker))
                continue; // creature not in this sandbox (shouldn't happen, but safe)

            // Find the defender by Player.Id in ctx.AllPlayers.
            object? defender = decl.DefendingPlayerOrPlaneswalker switch
            {
                Player p => ctx.AllPlayers.FirstOrDefault(cp => cp.Id == p.Id),
                _ => null // planeswalkers not supported in this simplification
            };
            if (defender == null)
                defender = LegalAttacks.Focus(ctx, ctx.Self);
            if (defender == null) continue;

            remapped.Add(new AttackerDeclaration(localAttacker, defender));
        }

        return remapped.Count == 0 ? CombatPlan.None : new CombatPlan(remapped);
    }

    /// <summary>
    /// Re-maps a <see cref="BlockPlan"/> from a foreign sandbox to the current
    /// sandbox — the blocker-side mirror of <see cref="RemapCombatPlan"/>.
    ///
    /// <para>
    /// A scripted plan may reference creatures from a DIFFERENT sandbox (the
    /// Advance sandbox that generated the move list). The engine matches block
    /// assignments by object reference (<c>CombatFlow</c> groups blockers with
    /// <c>GroupBy(b =&gt; b.Attacker)</c> against THIS game's declared attackers),
    /// so foreign objects never match and the block silently no-ops. Per
    /// (Blocker, Attacker) pair, BOTH ends are resolved against the current
    /// sandbox by <see cref="Card.InstanceId"/> (stable across clones —
    /// <see cref="Majik.Core.Simulation.GameStateCloner"/> preserves it): the
    /// blocker among <paramref name="eligibleBlockers"/> (this seat's eligible
    /// battlefield creatures) and the attacker among <paramref name="attackers"/>
    /// (the opposing creatures actually declared this combat). Any pair with an
    /// unmappable end is silently dropped — the same graceful degradation as the
    /// attack remap; if every pair drops the plan degrades to
    /// <see cref="BlockPlan.None"/>.
    /// </para>
    /// </summary>
    internal static BlockPlan RemapBlockPlan(
        BlockPlan foreignPlan,
        IReadOnlyList<Permanent> attackers,
        IReadOnlyList<Permanent> eligibleBlockers)
    {
        // Lookups from InstanceId to current-sandbox creatures.
        var attackersById = attackers.ToDictionary(c => c.InstanceId);
        var blockersById = eligibleBlockers.ToDictionary(c => c.InstanceId);

        var remapped = new List<BlockerDeclaration>(foreignPlan.Blockers.Count);
        foreach (var decl in foreignPlan.Blockers)
        {
            if (!blockersById.TryGetValue(decl.Blocker.InstanceId, out var localBlocker))
                continue; // blocker not eligible in this sandbox → drop the pair
            if (!attackersById.TryGetValue(decl.Attacker.InstanceId, out var localAttacker))
                continue; // attacker not declared in this sandbox → drop the pair

            remapped.Add(new BlockerDeclaration(localBlocker, localAttacker));
        }

        return remapped.Count == 0 ? BlockPlan.None : new BlockPlan(remapped);
    }

    /// <inheritdoc/>
    public async Task<BlockPlan> DeclareBlockersAsync(
        GameContext ctx,
        IReadOnlyList<Permanent> attackersAll,
        IReadOnlyList<Permanent> eligibleBlockersAll,
        CancellationToken ct = default)
    {
        // Deferral animated-noncreature-as-combatant (4B) — Permanent-typed
        // lists. The search bot's block solver keys off Creature; project to the
        // real-Creature subset (an animated manland attacker is simply not
        // separately blocked, and a manland is not chosen as a blocker, by the
        // search bot in v1 — the engine handles its combat damage regardless).
        var attackers = attackersAll.Creatures().ToList();
        var eligibleBlockers = eligibleBlockersAll.Creatures().ToList();

        // Rollout mode short-circuit.
        if (_script.Count == 0 && _rolloutStrategy != null)
            return LegalBlocks.Ensure(ctx, LegalBlocks.Ensure(
                _rolloutStrategy.PickBlockers(ctx, _seat, attackers, eligibleBlockers), attackersAll, eligibleBlockersAll));

        var moves = BuildBlockerMoves(ctx, attackers, eligibleBlockers);
        var decision = new SimDecision(SimDecisionKind.DeclareBlockers, moves);

        var chosen = await DecideAsync(decision, ct).ConfigureAwait(false);

        // Materialize the BlockPlan. As with attacks (see DeclareAttackersAsync),
        // the scripted plan may reference creatures from a different sandbox —
        // re-map every (Blocker, Attacker) pair to THIS sandbox's objects via
        // InstanceId so the engine's reference-keyed matching actually fires.
        var rawPlan = chosen.BlockPlan;
        if (rawPlan == null || rawPlan.Blockers.Count == 0)
            return BlockPlan.None;

        return LegalBlocks.Ensure(ctx, LegalBlocks.Ensure(
            RemapBlockPlan(rawPlan, attackers, eligibleBlockers), attackersAll, eligibleBlockersAll));
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Priority enumeration is provided by <see cref="LegalActionEnumerator.ForPriority"/>
    /// (Task D2). The full legal set (Pass + land drops + castable spells + activated
    /// abilities) is surfaced as MCTS decision nodes.
    ///
    /// Script consumption is aligned to SUBSTANTIVE windows (BREAK-4 fix): a
    /// scripted priority move is consumed only where capture mode would pause
    /// — i.e. where <see cref="LegalActionEnumerator.ForPriority"/> offers
    /// more than Pass. Pass-only windows (the mid-stack re-ask after a cast,
    /// the seat's own combat asks with nothing castable, …) are auto-drained
    /// by <c>EngineSimulator.DriveToDecisionUnsafe</c> in capture mode and
    /// never become tree nodes, so replay must auto-pass them WITHOUT
    /// consuming. Pre-fix the next scripted move was consumed at the next
    /// priority ask whatever it was; after a cast that is the mid-stack
    /// re-ask, where a sorcery is rejected (CR 117.1) and treated as a pass —
    /// the move was silently wasted, so multi-window paths replayed as if
    /// their later moves never happened.
    /// </remarks>
    public async Task<PriorityAction> ChoosePriorityActionAsync(
        GameContext ctx,
        CancellationToken ct = default)
    {
        // If the script is non-empty:
        //   - If the next scripted move is a Priority move AND this window is
        //     substantive (capture mode would pause here), dequeue and replay it,
        //     remapping any card/ability references from the live objects (which
        //     authored the move) to the sandbox-cloned equivalents by InstanceId.
        //   - Otherwise auto-pass without consuming: either the next move is for
        //     DeclareAttackers / DeclareBlockers, or this is a pass-only window
        //     that capture mode would have auto-drained (no tree node here).
        if (_script.Count > 0)
        {
            if (_script.Peek().PriorityAction != null && IsSubstantivePriorityWindow(ctx))
                return RemapPriorityActionToSandbox(_script.Dequeue().PriorityAction!, ctx);
            return PriorityAction.Pass;
        }

        // Rollout mode: script exhausted and a rollout strategy is configured.
        // Priority in rollout mode ALWAYS passes — this ensures the rollout
        // evaluation reflects the actual board state resulting from the scripted
        // moves, without the rollout "fixing" a sub-optimal scripted pass. The
        // contrast between PlayLand (land on board) and Pass (land in hand) is
        // visible in the terminal BoardEval via the ManaSources term.
        if (_rolloutStrategy != null)
            return PriorityAction.Pass;

        // Build full legal move set via LegalActionEnumerator (Task D2).
        // This includes Pass + land drops + castable spells + activated abilities.
        var legalActions = LegalActionEnumerator.ForPriority(ctx, _seat);
        var moves = legalActions
            .Select(SimMove.FromPriorityAction)
            .ToList();

        // Ensure Pass is always present.
        if (moves.Count == 0)
            moves.Add(SimMove.FromPriorityAction(PriorityAction.Pass));

        var decision = new SimDecision(SimDecisionKind.Priority, moves);
        var chosen = await DecideAsync(decision, ct).ConfigureAwait(false);

        return chosen.PriorityAction ?? PriorityAction.Pass;
    }

    /// <summary>
    /// True when this priority window is SUBSTANTIVE — i.e. capture mode would
    /// pause here and the tree has a node for it. Uses the SAME classification
    /// as capture mode: capture builds its move list from
    /// <see cref="LegalActionEnumerator.ForPriority"/> (Pass always included,
    /// always first) and <c>EngineSimulator.DriveToDecisionUnsafe</c>
    /// auto-drains any decision whose move list is exactly [Pass]. So a window
    /// is substantive iff the enumerator offers anything beyond Pass.
    /// </summary>
    private bool IsSubstantivePriorityWindow(GameContext ctx) =>
        LegalActionEnumerator.ForPriority(ctx, _seat).Count > 1;

    // ── Declarative choice sink — face policy + fallback ──────────────────────

    /// <summary>
    /// CR 712.3 — the MDFC face prompt is NOT a searched decision (it fires
    /// mid-cast, inside the CastSpell the search already chose), so it flows
    /// through this declarative sink rather than <see cref="ChoosePriorityActionAsync"/>.
    /// SearchAgent does not override the interface-default <c>ChooseAsync</c>
    /// otherwise, which picks the first candidate — the front face — and leaves
    /// MDFC-land hands mana-locked in BOTH capture and rollout modes (the searched
    /// seat is a SearchAgent in both). Route MDFC face prompts through
    /// <see cref="Heuristic.MdfcFacePolicy"/> (same policy as BotPlayerAgent / the
    /// sandbox opponent) so the deadlock case resolves to the land face; every
    /// other prompt delegates to the deterministic fallback unchanged.
    /// </summary>
    public Task<IReadOnlyList<object>> ChooseAsync(
        GameContext ctx, ChoiceRequest req, CancellationToken ct = default)
    {
        var candidates = req.Candidates ?? Array.Empty<object>();
        if (Heuristic.MdfcFacePolicy.TryPick(ctx, _seat, candidates, out var face))
            return Task.FromResult<IReadOnlyList<object>>(new object[] { face });
        if (req.Kind == ChoiceKind.YesNo)
            return Task.FromResult(Heuristic.YesNoPolicy.Answer(_seat, ctx, req));
        return _fallback.ChooseAsync(ctx, req, ct);
    }

    // ── Non-searched prompts — delegate to fallback ───────────────────────────

    public Task<MulliganDecision> ChooseMulliganAsync(
        GameContext ctx, IReadOnlyList<ICard> hand, int mulligansTaken,
        CancellationToken ct = default)
        => _fallback.ChooseMulliganAsync(ctx, hand, mulligansTaken, ct);

    public Task<bool> ChooseToPayAsync(GameContext? ctx, PaymentOffer offer, CancellationToken ct = default)
        => Task.FromResult(PaymentOfferPolicy.ShouldPay(offer));

    public Task<IReadOnlyList<ICard>> ChooseCardsToBottomAsync(
        GameContext ctx, IReadOnlyList<ICard> hand, int countToBottom,
        CancellationToken ct = default)
        => _fallback.ChooseCardsToBottomAsync(ctx, hand, countToBottom, ct);

    /// <summary>
    /// Target choice is NOT a searched decision (it happens inside a cast the
    /// search already chose). Non-empty candidate pools keep the deterministic
    /// fallback (first-N pick — stable across identical sims). An EMPTY pool
    /// with a required target goes through <see cref="Heuristic.TargetPolicy"/>,
    /// whose label-driven synthesis (burn → opponent face, removal → biggest
    /// enemy creature, …) is what lets in-sim targeted instants/sorceries
    /// actually complete now that the sandbox carries a spell-definition
    /// resolver — the deterministic fallback would supply zero targets and
    /// CR 601.2c would reject every such cast.
    /// </summary>
    public Task<IReadOnlyList<object>> ChooseTargetsAsync(
        GameContext ctx, TargetRequest request, CancellationToken ct = default)
        => (request.LegalCandidates.Count == 0 || request.CandidatesSynthesized) && request.MinTargets > 0
            ? Task.FromResult(Heuristic.TargetPolicy.Pick(ctx, _seat, request))
            : _fallback.ChooseTargetsAsync(ctx, request, ct);

    public Task<int> ChooseXAsync(
        GameContext ctx, ICard source, CancellationToken ct = default)
        => _fallback.ChooseXAsync(ctx, source, ct);

    public Task<int> ChooseModeAsync(
        GameContext ctx,
        IReadOnlyList<string> modes,
        IReadOnlyList<BotIntent>? modeIntents = null,
        CancellationToken ct = default)
        => _fallback.ChooseModeAsync(ctx, modes, modeIntents, ct);

    public Task<IReadOnlyList<int>> ChooseModesAsync(
        GameContext ctx,
        IReadOnlyList<string> modes,
        int minModes,
        int maxModes,
        IReadOnlyList<BotIntent>? modeIntents = null,
        CancellationToken ct = default)
        => _fallback.ChooseModesAsync(ctx, modes, minModes, maxModes, modeIntents, ct);

    public Task<int> ChooseModeAmongAsync(
        GameContext ctx,
        IReadOnlyList<string> modes,
        IReadOnlyList<string?> unavailableReasons,
        IReadOnlyList<BotIntent>? modeIntents = null,
        CancellationToken ct = default)
        => _fallback.ChooseModeAmongAsync(ctx, modes, unavailableReasons, modeIntents, ct);

    public Task<IReadOnlyList<int>> ChooseModesAmongAsync(
        GameContext ctx,
        IReadOnlyList<string> modes,
        int minModes,
        int maxModes,
        IReadOnlyList<string?> unavailableReasons,
        IReadOnlyList<BotIntent>? modeIntents = null,
        CancellationToken ct = default)
        => _fallback.ChooseModesAmongAsync(ctx, modes, minModes, maxModes, unavailableReasons, modeIntents, ct);

    public Task<IReadOnlyList<ITriggeredAbility>> OrderTriggersAsync(
        GameContext ctx, IReadOnlyList<ITriggeredAbility> mine,
        CancellationToken ct = default)
        => _fallback.OrderTriggersAsync(ctx, mine, ct);

    public Task<Majik.Core.Payments.PaymentAnswer> ChoosePaymentAsync(
        GameContext ctx, Majik.Core.Payments.PaymentRequest request, CancellationToken ct = default)
        => _fallback.ChoosePaymentAsync(ctx, request, ct);

    public Task<ScryAction.ScryDecision> ChooseScryDecisionAsync(
        GameContext? ctx, IReadOnlyList<ICard> peeked, CancellationToken ct = default)
        => _fallback.ChooseScryDecisionAsync(ctx, peeked, ct);

    public Task<SurveilAction.SurveilDecision> ChooseSurveilDecisionAsync(
        GameContext? ctx, IReadOnlyList<ICard> peeked, CancellationToken ct = default)
        => _fallback.ChooseSurveilDecisionAsync(ctx, peeked, ct);

    // ── Priority action sandbox remap ─────────────────────────────────────────

    /// <summary>
    /// Remaps a <see cref="PriorityAction"/> from live objects (authored by the
    /// MCTS search) to the corresponding sandbox-cloned objects by InstanceId.
    /// This is necessary because <see cref="SimMove.FromPriorityAction"/> wraps
    /// the live card references, but the sandbox engine works with cloned copies.
    ///
    /// <para>
    /// For <see cref="PriorityAction.PlayLand"/>: find the cloned land in
    /// <paramref name="ctx"/>'s seat hand by InstanceId.
    /// For <see cref="PriorityAction.CastSpell"/>: find the cloned card by InstanceId.
    /// Other action kinds (Pass, ActivateAbility, etc.) are returned as-is —
    /// Pass needs no remap; ActivateAbility remap is Phase 2 scope.
    /// Falls back to Pass on any remap failure.
    /// </para>
    /// </summary>
    private PriorityAction RemapPriorityActionToSandbox(PriorityAction action, GameContext ctx)
    {
        return action switch
        {
            PriorityAction.PassAction => PriorityAction.Pass,

            PriorityAction.PlayLand pl =>
                // Guard: sandbox context must allow a land play. A scripted PlayLand
                // was valid in the live priority window where it was chosen, but the
                // sandbox may be at a different turn/phase (e.g. replaying through
                // the opponent's priority windows) where land play is illegal.
                // Returning Pass here prevents the sandbox PriorityLoop from rejecting
                // the action and emitting spurious log noise; forward progress is
                // preserved (pass → next priority holder).
                ctx.LandPlayAvailable
                    ? _seat.Zones.Hand.GetCards()
                        .FirstOrDefault(c => c.InstanceId == pl.Land.InstanceId) is { } clonedLand
                        ? new PriorityAction.PlayLand(clonedLand, HoldPriority: pl.HoldPriority)
                        : PriorityAction.Pass // not found in sandbox hand → pass
                    : PriorityAction.Pass, // land play not legal in this sandbox window → pass

            PriorityAction.CastSpell cs =>
                // Find the cloned card in the current sandbox hand by InstanceId.
                _seat.Zones.Hand.GetCards()
                    .FirstOrDefault(c => c.InstanceId == cs.Card.InstanceId) is { } clonedCard
                    // Kicker / evoke costs name cards: rebind them to the sandbox copy.
                    ? (PriorityAction?)CastCostRemap.Rebind(cs, clonedCard, _seat, cs.Targets, ctx.AllPlayers) ?? PriorityAction.Pass
                    : PriorityAction.Pass, // not found → pass (safe fallback)

            _ => action, // Pass, ActivateManaAbility, ActivateAbility: return as-is
        };
    }

    // ── Legal-move builders ───────────────────────────────────────────────────

    private static List<SimMove> BuildAttackerMoves(
        GameContext ctx,
        IReadOnlyList<Permanent> eligibleAttackers)
    {
        // Filter to creatures that CAN contribute offensively (power > 0 is the
        // same heuristic CombatSearch uses to avoid pointless 0-power attackers).
        // We still include the empty-attack unconditionally (always legal).
        var usable = eligibleAttackers
            .Where(c => c.GetEffectivePower() > 0)
            .ToList();

        if (usable.Count > TopKAttackers)
            usable = usable.OrderByDescending(c => c.GetEffectivePower()).Take(TopKAttackers).ToList();

        // The opponent the moves attack; each declaration is brought to its
        // attacker's legal defenders by LegalAttacks.Ensure (CR 802.3).
        var defender = LegalAttacks.Focus(ctx, ctx.Self)
                       ?? ctx.Self;

        var totalEligible = usable.Count;
        var n = usable.Count;

        // Enumerate all non-empty attacker subsets (mirrors CombatSearch.SearchSubsets).
        // ORDERING: sort subsets by descending popcount (all-out attack first, then
        // n-1 attackers, etc.) so MCTS explores the most aggressive / highest-damage
        // plans before smaller subsets. With a limited iteration budget (e.g. 150 iter
        // over 257 subsets) the tail of the queue is never reached; putting the most
        // tactically important subsets at the front ensures they are evaluated first.
        // Empty attack is appended LAST so that aggressive moves dominate early visits.
        var nonEmptyMoves = new List<SimMove>(1 << Math.Min(n, 10));
        for (long mask = 1; mask < (1L << n); mask++)
        {
            var subset = new List<AttackerDeclaration>(n);
            for (var i = 0; i < n; i++)
            {
                if ((mask & (1L << i)) != 0)
                    subset.Add(new AttackerDeclaration(usable[i], defender));
            }
            var plan = new CombatPlan(subset);
            nonEmptyMoves.Add(SimMove.FromCombatPlan(plan, eligibleCount: totalEligible));
        }

        // Sort descending by attacker count: all-out attack first, singletons last.
        // Within same count, order by descending total power so highest-damage
        // subsets lead (kills opponent fastest → highest reward under lethal-proximity eval).
        nonEmptyMoves.Sort((a, b) =>
        {
            var ca = a.CombatPlan?.Attackers.Count ?? 0;
            var cb = b.CombatPlan?.Attackers.Count ?? 0;
            if (ca != cb) return cb.CompareTo(ca); // descending attacker count
            var pa = a.CombatPlan?.Attackers.Sum(d => d.Attacker.CombatDamagePower()) ?? 0;
            var pb = b.CombatPlan?.Attackers.Sum(d => d.Attacker.CombatDamagePower()) ?? 0;
            return pb.CompareTo(pa); // descending total power
        });

        // Build final list: non-empty moves first (high-card first), empty attack last.
        var moves = new List<SimMove>(nonEmptyMoves.Count + 1);
        moves.AddRange(nonEmptyMoves);
        // Empty attack appended last — IsEmptyAttack is checked explicitly in
        // SearchStrategy.PickAttackers and PickRolloutMove, so position doesn't affect
        // correctness; it just means "no attack" is tried after aggressive plans.
        moves.Add(SimMove.FromCombatPlan(CombatPlan.None, eligibleCount: totalEligible));

        return moves;
    }

    // ── Block-move enumeration cap ────────────────────────────────────────────
    // Single-blocker-per-attacker assignments: O(attackers × blockers).
    // Gang-block pairs (two blockers on one attacker): O(attackers × C(blockers,2)).
    // The cap below limits the total produced so the legal-move list stays tractable
    // even on large boards. 50 is generous: 2 attackers × 5 blockers = 10 singles +
    // 2 × C(5,2) = 20 pairs + 1 no-block = 31 — well under the cap. The greedy plan
    // is always included so the search always has at least one "smart" option.
    private const int MaxBlockMoves = 50;

    /// <summary>
    /// Enumerate a bounded, diverse set of legal block assignments for MCTS:
    ///
    /// <list type="number">
    ///   <item>No-block (always first).</item>
    ///   <item>
    ///     Every 1-to-1 assignment (each eligible blocker on each attacker),
    ///     including chump blocks (blocker dies) and trades — not only hard-blocks
    ///     where the blocker survives. This is the key enrichment over the old
    ///     greedy-only enumeration.
    ///   </item>
    ///   <item>
    ///     A bounded set of 2-blocker gang assignments (two blockers on the same
    ///     attacker), useful for trading a small gang into a large attacker.
    ///     Gang blocks are enumerated attacker-by-attacker, pair-by-pair, and
    ///     stop as soon as <see cref="MaxBlockMoves"/> is reached.
    ///   </item>
    ///   <item>
    ///     The greedy CombatPolicy plan as a heuristic "smart" anchor — always
    ///     included when non-empty (it may already appear from the 1-to-1 sweep
    ///     but is de-duplicated by Key).
    ///   </item>
    /// </list>
    ///
    /// De-duplication is by <see cref="SimMove.Key"/> to avoid feeding the same
    /// plan to MCTS under two different nodes.
    ///
    /// Cap: <see cref="MaxBlockMoves"/>. Enumeration terminates once the cap is
    /// reached, so the number of options is always bounded regardless of board size.
    /// </summary>
    internal static List<SimMove> BuildBlockerMoves(
        GameContext ctx,
        IReadOnlyList<Permanent> attackers,
        IReadOnlyList<Permanent> eligibleBlockers)
    {
        // Start with "no block" (always legal and always first).
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var moves = new List<SimMove>();

        void TryAdd(SimMove m)
        {
            if (moves.Count < MaxBlockMoves && seen.Add(m.Key))
                moves.Add(m);
        }

        TryAdd(SimMove.FromBlockPlan(BlockPlan.None));

        if (attackers.Count == 0 || eligibleBlockers.Count == 0)
            return moves;

        // ── 1-to-1 assignments: every eligible blocker on every attacker ─────
        // Includes chump blocks (blocker dies) and trades — not just hard-blocks.
        // This is the primary enrichment: the old greedy-only enumerator only added
        // survive-filtered blocks; here ANY assignment is explored.
        foreach (var att in attackers)
        {
            foreach (var blk in eligibleBlockers)
            {
                // CR 509.1b — only legal (blocker, attacker) pairs may block.
                if (!BlockLegality.CanBlock(blk, att, out _)) continue;
                var plan = new BlockPlan(new[] { new BlockerDeclaration(blk, att) });
                TryAdd(SimMove.FromBlockPlan(plan));
                if (moves.Count >= MaxBlockMoves) goto done;
            }
        }

        // ── 2-blocker gang assignments (one attacker, two blockers) ──────────
        // Enumerate blocker pairs for each attacker. Useful when two small
        // blockers can gang-kill a large attacker that neither can handle alone.
        // Bounded: at most C(eligibleBlockers.Count, 2) pairs per attacker.
        foreach (var att in attackers)
        {
            for (int i = 0; i < eligibleBlockers.Count; i++)
            {
                // CR 509.1b — both gang members must be legal against att.
                if (!BlockLegality.CanBlock(eligibleBlockers[i], att, out _)) continue;
                for (int j = i + 1; j < eligibleBlockers.Count; j++)
                {
                    if (!BlockLegality.CanBlock(eligibleBlockers[j], att, out _)) continue;
                    var plan = new BlockPlan(new[]
                    {
                        new BlockerDeclaration(eligibleBlockers[i], att),
                        new BlockerDeclaration(eligibleBlockers[j], att),
                    });
                    TryAdd(SimMove.FromBlockPlan(plan));
                    if (moves.Count >= MaxBlockMoves) goto done;
                }
            }
        }

        done:

        // ── Greedy CombatPolicy plan as heuristic anchor ─────────────────────
        // Always include the greedy plan (if non-empty) so the search has at
        // least one "smart" heuristic option even when the cap is reached.
        // De-duplication via seen ensures no double-counting.
        var policy = new CombatPolicy(ArchetypeWeights.Default);
        var greedyPlan = policy.PickBlockers(ctx, ctx.Self, attackers, eligibleBlockers);
        if (greedyPlan.Blockers.Count > 0)
        {
            var greedyMove = SimMove.FromBlockPlan(greedyPlan);
            if (seen.Add(greedyMove.Key))
                moves.Add(greedyMove);
        }

        return moves;
    }

    // #4610: IPlayerAgent has no default implementations. SearchAgent answers these
    // prompts as the interface used to answer for it (BaselineAnswers).

    public void NotifyActionReversed(string reason) { }

    public Task<Player?> ChoosePlayerAsync(GameContext? ctx, IReadOnlyList<Player> candidates, string label, BotIntent intent = BotIntent.None, CancellationToken ct = default) =>
        BaselineAnswers.ChoosePlayerAsync(this, ctx, candidates, label, intent, ct);

    public Task<IReadOnlyList<int>> ChooseDamageDivisionAsync(GameContext? ctx, ICard source, int totalDamage, IReadOnlyList<object> targets, CancellationToken ct = default) =>
        BaselineAnswers.ChooseDamageDivisionAsync(this, ctx, source, totalDamage, targets, ct);

    public Task<IReadOnlyList<int>> ChooseCombatDamageAssignmentAsync(GameContext? ctx, Majik.Core.Combat.CombatDamageChoice choice, CancellationToken ct = default) =>
        BaselineAnswers.ChooseCombatDamageAssignmentAsync(this, ctx, choice, ct);

    public Task<ManaColor> ChooseColorAsync(GameContext? ctx, string sourceLabel, ManaColor fallback = ManaColor.White, CancellationToken ct = default) =>
        BaselineAnswers.ChooseColorAsync(this, ctx, sourceLabel, fallback, ct);

    public Task<ICard?> ChooseRevealCardFromHandAsync(GameContext? ctx, IReadOnlyList<ICard> matching, string matchLabel, CancellationToken ct = default) =>
        BaselineAnswers.ChooseRevealCardFromHandAsync(this, ctx, matching, matchLabel, ct);

    public Task<string> ChooseCardNameAsync(GameContext? ctx, CardNameRequest request, CancellationToken ct = default) =>
        BaselineAnswers.ChooseCardNameAsync(this, ctx, request, ct);

    public Task<string> ChooseCardNameAsync(GameContext? ctx, IReadOnlyList<string> suggested, string constraintLabel, string fallback = "", CancellationToken ct = default) =>
        BaselineAnswers.ChooseCardNameAsync(this, ctx, suggested, constraintLabel, fallback, ct);

    public Task<int> ChooseReplacementOrderAsync(GameContext ctx, IReadOnlyList<string> orders, CancellationToken ct = default) =>
        BaselineAnswers.ChooseReplacementOrderAsync(this, ctx, orders, ct);

    public Task<bool> ChooseExploreKeepOnTopAsync(GameContext? ctx, ICard exploringCreature, ICard revealedCard, CancellationToken ct = default) =>
        BaselineAnswers.ChooseExploreKeepOnTopAsync(this, ctx, exploringCreature, revealedCard, ct);

    public Task<bool> ChooseClashTopOrBottomAsync(GameContext? ctx, ICard revealedCard, CancellationToken ct = default) =>
        BaselineAnswers.ChooseClashTopOrBottomAsync(this, ctx, revealedCard, ct);

    public Task<ICard?> ChooseLibraryPickAsync(GameContext? ctx, IReadOnlyList<ICard> candidates, string kindLabel, bool optional, CancellationToken ct = default) =>
        BaselineAnswers.ChooseLibraryPickAsync(this, ctx, candidates, kindLabel, optional, ct);

    // #5179 — a yes or no is answered as the seat's bot answers it, so the
    // search plays the game that will be played.
    public Task<bool> ChooseYesNoAsync(GameContext? ctx, string question, string? sourceCardName, CancellationToken ct = default) =>
        Task.FromResult(Heuristic.YesNoPolicy.Accepts(_seat, ctx, question, BotIntent.None, sourceCardName));

    public Task<bool> ChooseYesNoAsync(string question, BotIntent intent, CancellationToken ct = default) =>
        Task.FromResult(Heuristic.YesNoPolicy.Accepts(_seat, view: null, question, intent, sourceName: null));

    public Task<bool> ChooseOptionalAsync(string question, BotIntent intent, string? sourceCardName, CancellationToken ct = default) =>
        Task.FromResult(Heuristic.YesNoPolicy.Accepts(_seat, view: null, question, intent, sourceCardName));

    public Task<ICard?> ChooseFromHandAsync(Player chooser, IReadOnlyList<ICard> candidates, bool optional, BotIntent intent, CancellationToken ct = default) =>
        BaselineAnswers.ChooseFromHandAsync(this, chooser, candidates, optional, intent, ct);

    public Task<IReadOnlyList<ICard>> ChooseAndOrderFromHandAsync(Player chooser, IReadOnlyList<ICard> candidates, int count, BotIntent intent, CancellationToken ct = default) =>
        BaselineAnswers.ChooseAndOrderFromHandAsync(this, chooser, candidates, count, intent, ct);

    public Task<ICard?> ChooseFromBattlefieldAsync(Player chooser, IReadOnlyList<ICard> candidates, bool optional, BotIntent intent, CancellationToken ct = default) =>
        BaselineAnswers.ChooseFromBattlefieldAsync(this, chooser, candidates, optional, intent, ct);

    public Task<IReadOnlyList<ICard>> ChooseSubsetToSacrificeAsync(GameContext? ctx, IReadOnlyList<ICard> candidates, int minCount, int maxCount, BotIntent intent = BotIntent.None, CancellationToken ct = default) =>
        BaselineAnswers.ChooseSubsetToSacrificeAsync(this, ctx, candidates, minCount, maxCount, intent, ct);

    public Task<(IReadOnlyList<ICard> PileOne, IReadOnlyList<ICard> PileTwo)> SplitIntoPilesAsync(GameContext? ctx, IReadOnlyList<ICard> objects, BotIntent intent = BotIntent.None, CancellationToken ct = default) =>
        BaselineAnswers.SplitIntoPilesAsync(this, ctx, objects, intent, ct);

    public Task<int> ChoosePileAsync(GameContext? ctx, IReadOnlyList<ICard> pileOne, IReadOnlyList<ICard> pileTwo, string label, BotIntent intent = BotIntent.None, CancellationToken ct = default) =>
        BaselineAnswers.ChoosePileAsync(this, ctx, pileOne, pileTwo, label, intent, ct);

    public Task<ICard?> ChooseFromPileAsync(Player chooser, IReadOnlyList<ICard> candidates, string pileLabel, bool optional, BotIntent intent, CancellationToken ct = default) =>
        BaselineAnswers.ChooseFromPileAsync(this, chooser, candidates, pileLabel, optional, intent, ct);

    public Task<ICard?> ChooseFromRevealedAsync(GameContext? ctx, IReadOnlyList<ICard> revealed, IReadOnlyList<ICard> eligible, bool optional, string label, CancellationToken ct = default) =>
        BaselineAnswers.ChooseFromRevealedAsync(this, ctx, revealed, eligible, optional, label, ct);

    public bool WantsSynthesizedTargetCandidates => false;

    public Majik.Core.Decisions.SeatKind Kind => Majik.Core.Decisions.SeatKind.Bot;

    public bool RepromptsAfterReversal => false;
}
