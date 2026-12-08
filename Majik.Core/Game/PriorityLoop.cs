using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.Zones;

namespace Majik.Core.Game;

/// <summary>
/// Async driver for one priority "round" (Rule 117): each player in APNAP
/// order is given priority until all pass in succession. If the stack has
/// objects when all pass, the top resolves and the round restarts. If the
/// stack is empty, the round ends.
///
/// Stays out of <see cref="PriorityManager"/> proper to keep that class
/// agent-free; this orchestrator owns the await loop.
/// </summary>
public sealed class PriorityLoop
{
    private readonly IReadOnlyList<Player> _players;
    private readonly PriorityManager _priority;
    private readonly Majik.Core.Stack.Stack _stack;
    private readonly StackResolver _stackResolver;
    private readonly ZoneService _zoneService;
    private readonly IReadOnlyDictionary<Player, IPlayerAgent> _agents;
    private readonly Func<int> _turnNumberAccessor;
    private readonly Func<StepStateType?> _phaseAccessor;
    // Live per-turn tally accessor. Threaded into every GameContext this loop
    // builds so resolution-time effects (dynamic-X connive) and context-aware
    // activation gates can read per-turn counts off rc.Game.TurnState. Null in
    // legacy harnesses that don't own a TurnState (the GameContext then carries
    // a null TurnState — consumers null-guard).
    private readonly Func<TurnState?>? _turnStateAccessor;
    private readonly LandDropTracker _landDropTracker;
    private readonly Func<Player, PriorityAction.CastSpell, GameContext, Task<bool>>? _castDispatcher;
    private readonly Func<Player, PriorityAction.ActivateAbility, GameContext, Task<bool>>? _activateDispatcher;
    private readonly Func<Player, PriorityAction.ActivateLoyaltyAbility, GameContext, Task<bool>>? _loyaltyDispatcher;
    private readonly Action<Player, PriorityAction.ActivateManaAbility>? _manaAbilityDispatcher;
    // Slice 5a — server-side auto-pass plumbing. All three are optional;
    // when null the loop falls back to its pre-Slice-5a behaviour
    // (always prompt the agent). Wired by GameFacade for the server-side
    // human-portal path; left null in unit tests / bot-vs-bot harnesses.
    private readonly Func<Player, IAutoPassPrefsView?>? _autoPassPrefsProvider;
    // True when the engine has narrowed the priority window to PASS-ONLY
    // (no lands, no castable spells, no activatable abilities). Built by
    // the upper Majik.Core.Api layer (PriorityKinds.IsPassOnly fed with
    // PriorityKinds.Build), passed in as a predicate to keep PriorityLoop
    // unaware of the wire command types.
    private readonly Func<GameContext, bool>? _isPassOnlyDeadWindow;
    // CR 603.3 — agent-aware drain of pending triggered abilities. When
    // supplied, PriorityLoop owns the drain (calling this delegate, which
    // routes to TriggerManager.PutPendingTriggersOnStackAsync so the
    // controller's agent is prompted for any targeted trigger's targets)
    // and suppresses PriorityManager's built-in SYNC drain (which would
    // otherwise auto-pick first-eligible). The delegate is invoked at the
    // same logical points the sync drain fired — every time a player is
    // about to receive priority and could act on a freshly-fired trigger.
    // Null in legacy / unit harnesses (TurnDriver wires it in production):
    // the loop then leaves PriorityManager's sync drain in charge, exactly
    // preserving pre-change behaviour for those callers.
    private readonly Func<Player, GameContext, CancellationToken, Task>? _asyncTriggerDrain;
    // CR 704.1 / 704.3 / 704.4 — check state-based actions whenever a player
    // WOULD receive priority and after each stack object resolves, looping
    // until none apply (704.3). Supplied by TurnDriver (which owns the
    // StateBasedActions service + the player list). Null in legacy / unit
    // harnesses that construct PriorityLoop without an SBA service — those
    // keep the pre-change behaviour (SBAs checked only at turn boundaries),
    // exactly preserving prior callers. CR 704.4 / 117.5 ordering: this runs
    // BEFORE the trigger drain (_asyncTriggerDrain) so SBAs fire, then any
    // pending triggers go on the stack, then the player gets priority.
    private readonly Func<ValueTask<bool>>? _checkStateBasedActions;
    private readonly Func<Majik.Core.Cards.ICard, Player, SpellDefinition?>? _spellDefinitions;
    private readonly Func<Player, Majik.Core.Cards.ICard, GameContext, CancellationToken, Task<bool>>? _castWithoutPayingManaCost;
    private readonly Func<Player, Majik.Core.Cards.ICard, GameContext, string?>? _whyNotCastWithoutPayingManaCost;
    // Where a LoopSafetyNet trip is published. Null in harnesses without a bus.
    private readonly Majik.Core.Events.IEventBus? _eventBus;
    private Player? _activePlayer;

    public PriorityLoop(
        IReadOnlyList<Player> players,
        PriorityManager priority,
        Majik.Core.Stack.Stack stack,
        StackResolver stackResolver,
        ZoneService zoneService,
        IReadOnlyDictionary<Player, IPlayerAgent> agents,
        Func<int> turnNumberAccessor,
        Func<StepStateType?> phaseAccessor,
        LandDropTracker landDropTracker,
        Func<Player, PriorityAction.CastSpell, GameContext, Task<bool>>? castDispatcher = null,
        Func<Player, PriorityAction.ActivateAbility, GameContext, Task<bool>>? activateDispatcher = null,
        Func<Player, PriorityAction.ActivateLoyaltyAbility, GameContext, Task<bool>>? loyaltyDispatcher = null,
        Action<Player, PriorityAction.ActivateManaAbility>? manaAbilityDispatcher = null,
        Func<Player, IAutoPassPrefsView?>? autoPassPrefsProvider = null,
        Func<GameContext, bool>? isPassOnlyDeadWindow = null,
        Func<Player, GameContext, CancellationToken, Task>? asyncTriggerDrain = null,
        Func<TurnState?>? turnStateAccessor = null,
        Func<ValueTask<bool>>? checkStateBasedActions = null,
        Majik.Core.Events.IEventBus? eventBus = null,
        Func<Majik.Core.Cards.ICard, Player, SpellDefinition?>? spellDefinitions = null,
        Func<Player, Majik.Core.Cards.ICard, GameContext, CancellationToken, Task<bool>>? castWithoutPayingManaCost = null,
        Func<Player, Majik.Core.Cards.ICard, GameContext, string?>? whyNotCastWithoutPayingManaCost = null)
    {
        _eventBus = eventBus;
        _castWithoutPayingManaCost = castWithoutPayingManaCost;
        _whyNotCastWithoutPayingManaCost = whyNotCastWithoutPayingManaCost;
        _castDispatcher = castDispatcher;
        _asyncTriggerDrain = asyncTriggerDrain;
        _checkStateBasedActions = checkStateBasedActions;
        _spellDefinitions = spellDefinitions;
        // CR 603.3 — when an agent-aware async drain is supplied, this loop
        // owns the drain; suppress PriorityManager's built-in sync drain so
        // pending targeted triggers are NOT auto-picked first-eligible before
        // we get a chance to prompt the controller's agent for targets.
        if (asyncTriggerDrain != null)
        {
            priority.SuppressInternalTriggerDrain = true;
        }
        _activateDispatcher = activateDispatcher;
        _loyaltyDispatcher = loyaltyDispatcher;
        _manaAbilityDispatcher = manaAbilityDispatcher;
        _players = players ?? throw new ArgumentNullException(nameof(players));
        _priority = priority ?? throw new ArgumentNullException(nameof(priority));
        _stack = stack ?? throw new ArgumentNullException(nameof(stack));
        _stackResolver = stackResolver ?? throw new ArgumentNullException(nameof(stackResolver));
        _zoneService = zoneService ?? throw new ArgumentNullException(nameof(zoneService));
        _agents = agents ?? throw new ArgumentNullException(nameof(agents));
        _turnNumberAccessor = turnNumberAccessor;
        _phaseAccessor = phaseAccessor;
        _turnStateAccessor = turnStateAccessor;
        // CR 305.2 — the per-turn one-land cap is engine-level and unconditional.
        // PriorityLoop must always own a tracker so PlayLand consumption is gated
        // uniformly for every actor (bot or human). Callers that don't otherwise
        // need a tracker should instantiate a fresh one.
        _landDropTracker = landDropTracker ?? throw new ArgumentNullException(nameof(landDropTracker));
        _autoPassPrefsProvider = autoPassPrefsProvider;
        _isPassOnlyDeadWindow = isPassOnlyDeadWindow;
    }

    /// <summary>
    /// CR 104.1 / 104.2a — true when at most one player is still in the game
    /// (everyone else has <see cref="Player.HasLost"/>). The game has ended;
    /// the loop must stop granting priority and stop resolving the stack.
    /// Same survivor-count rule <c>GameDriver.TryFinalizeOnSurvivorCount</c>
    /// uses to finalize the <see cref="GameResult"/>, so the halt here and
    /// the winner declaration there always agree (and a 3+ player game with
    /// one casualty correctly continues).
    /// </summary>
    private bool GameIsOver() => _players.Count(p => !p.HasLost) <= 1;

    /// <summary>
    /// Runs priority rounds until the stack is empty AND all players pass in
    /// succession on an empty stack (Rule 117.4 — phase can end).
    /// </summary>
    public async Task RunUntilRoundEndsAsync(Player activePlayer, CancellationToken ct = default)
    {
        _activePlayer = activePlayer;
        // LoopSafetyNet — committed actions + resolutions in this step, and the
        // stack's peak depth. A safety net, not CR 732 (see LoopSafetyNet).
        var stepActions = 0;
        var peakDepth = 0;
        try
        {
            await RunStepAsync(activePlayer, ct, () => ++stepActions, d => peakDepth = Math.Max(peakDepth, d))
                .ConfigureAwait(false);
        }
        finally
        {
            LoopSafetyNet.StepObserver?.Invoke(stepActions, peakDepth);
        }
    }

    /// <summary>
    /// One action by <paramref name="actor"/>, taken as a round takes it:
    /// state-based actions and waiting triggers first (CR 117.5), then the
    /// action. Returns false when the engine refused it. Nothing resolves.
    /// </summary>
    internal async Task<bool> ActAsync(
        Player activePlayer, Player actor, PriorityAction action, CancellationToken ct)
    {
        _activePlayer = activePlayer;
        _priority.InitializeForPhase(activePlayer);
        await CheckStateBasedActionsAsync().ConfigureAwait(false);
        if (_asyncTriggerDrain != null)
        {
            await _asyncTriggerDrain(activePlayer, MakeContext(activePlayer, activePlayer), ct).ConfigureAwait(false);
        }
        _priority.GivePriority(actor);
        return await ApplyActionAsync(actor, action, MakeContext(actor, activePlayer), ct).ConfigureAwait(false);
    }

    // CR 704 — no-op when the loop was built without a check.
    private async ValueTask CheckStateBasedActionsAsync()
    {
        if (_checkStateBasedActions is { } check) await check().ConfigureAwait(false);
    }

    private async Task RunStepAsync(
        Player activePlayer, CancellationToken ct, Func<int> countAction, Action<int> recordDepth)
    {
        while (true)
        {
            _priority.InitializeForPhase(activePlayer);

            // Drive one full pass: each player either acts (resets pass count)
            // or passes. Round ends when all players have passed in succession.
            // Safety cap on non-pass actions per round to catch infinite
            // agent loops (e.g. bot keeps proposing a cast whose payment
            // silently fails). 500 is well above any realistic round.
            const int kActionLimit = 500;
            var actionCount = 0;
            // Withdrawn casts (a cancel, or an engine-reversed cast at a seat
            // that is asked again) are not actions and leave priority where it
            // was; this separate, generous cap only stops a runaway client.
            const int kWithdrawnLimit = 5000;
            var withdrawnCount = 0;
            while (!_priority.AllPlayersPassed && !ct.IsCancellationRequested)
            {
                var current = _priority.CurrentPlayer
                    ?? throw new InvalidOperationException("No current priority holder");

                // CR 704.1 / 704.3 / 704.4 — check state-based actions BEFORE a
                // player receives priority (and BEFORE the trigger drain below,
                // per the 704.4 / 117.5 ordering: SBAs first, then put pending
                // triggers on the stack, then grant priority). The SBA service
                // loops internally until no action applies (704.3), so a 0/0
                // creature (Walking Ballista X=0) or a creature reduced to 0
                // toughness by a noncombat effect is in the graveyard before
                // this window's holder can act. No-op when not wired (legacy
                // unit harnesses).
                await CheckStateBasedActionsAsync().ConfigureAwait(false);

                // CR 104.1 / 104.2a — the game ends IMMEDIATELY when at most
                // one player remains (in a two-player game, the survivor wins
                // the moment the SBA sweep above marks the other player lost).
                // Stop the round right here: no more priority windows, no
                // trigger drain, and — critically — no further stack
                // resolution (the resolve below must never run a second burn
                // spell into a player who already lost to the first one).
                if (GameIsOver()) return;

                // CR 800.4a — a player who left the game in that check (a
                // state-based loss, a concession) is out of the round, and if
                // they held priority it has passed to the next player in turn
                // order. The players who had passed may now be all of them
                // (CR 117.4).
                if (_priority.AllPlayersPassed) break;
                current = _priority.CurrentPlayer
                    ?? throw new InvalidOperationException("No current priority holder");

                // CR 603.3 — drain any pending triggered abilities onto the
                // stack on the agent-aware async path BEFORE the current
                // holder decides, so a targeted trigger (e.g. Leyline of
                // Lightning's "deal 1 to any target", a Restless land's
                // attack trigger, an emblem) prompts its controller's agent
                // for targets instead of auto-picking first-eligible. This
                // is the same logical point PriorityManager's suppressed sync
                // drain fired at (a player about to receive priority); the
                // async drain groups by controller and preserves APNAP order
                // (CR 603.3b). A no-op when nothing is pending. Built once per
                // window off the active player's context (the async drain
                // re-resolves each trigger's controller + candidates itself).
                if (_asyncTriggerDrain != null)
                {
                    var drainCtx = MakeContext(activePlayer, activePlayer);
                    await _asyncTriggerDrain(activePlayer, drainCtx, ct).ConfigureAwait(false);
                }

                recordDepth(_stack.Count);
                if (_stack.Count > LoopSafetyNet.StackDepthLimit)
                {
                    TripSafetyNet($"the stack holds {_stack.Count} objects (cap {LoopSafetyNet.StackDepthLimit})", 0);
                    return;
                }

                // CR 800.4a — a player who has left the game is not in a
                // priority round (PriorityManager.PlayerLeft takes them out of
                // it). This is the net for a harness whose players have no
                // game to leave by: a lost player is passed for, never asked.
                if (current.HasLost)
                {
                    _priority.PassPriority();
                    continue;
                }

                var agent = _agents[current];
                var ctx = MakeContext(current, activePlayer);

                // Slice 5a — server-side auto-pass. Skip the agent prompt
                // entirely when the engine knows the window is dead AND
                // the viewer's prefs allow it. The agent's Prompt<T>
                // never fires → no SignalR prompt published → no client
                // round-trip. Bot agents are unaffected: the wiring at
                // GameFacade returns null for bot seats so this branch
                // never short-circuits a bot's decision path.
                if (TryAutoPass(current, ctx, out var autoAction))
                {
                    // Apply the synthesized pass directly. This mirrors
                    // the PassAction branch below (no priority shift
                    // beyond PassPriority) — no other side effects, no
                    // log entry, no event publish. The engine carries
                    // on exactly as if the agent had submitted Pass.
                    _priority.PassPriority();
                    _ = autoAction; // discard — value is always Pass
                    continue;
                }

                // CR 117.1 — the holder now actually has priority: SBAs ran and
                // pending triggers are on the stack (CR 117.5). Mark the decision
                // window for observers; it closes once the choice is made.
                PriorityAction action;
                _priority.SetDecidingPlayer(current);
                try
                {
                    action = await Majik.Core.Decisions.AgentDecisions.Of(agent).Ask(
                        new Majik.Core.Decisions.ChoosePriorityAction(
                            current,
                            new Majik.Core.Decisions.DecisionContext(Majik.Core.Decisions.DecisionReason.Priority) { View = ctx }),
                        ct).ConfigureAwait(false);
                }
                finally
                {
                    _priority.SetDecidingPlayer(null);
                }

                if (action is PriorityAction.PassAction)
                {
                    _priority.PassPriority();
                    continue;
                }

                if (actionCount + 1 > kActionLimit)
                {
                    System.Console.Error.WriteLine(
                        $"PRIORITY LOOP SAFETY: {kActionLimit} non-pass actions in one round, " +
                        $"actor={current.Name}, last action={action.GetType().Name}. Forcing round end.");
                    return;
                }

                bool applied;
                try
                {
                    applied = await ApplyActionAsync(current, action, ctx, ct).ConfigureAwait(false);
                }
                catch (Majik.Core.Players.Agents.CastCancelledException)
                {
                    // CR 732.1 — the player backed out of a cast or activation
                    // at one of its prompts; it has been rewound and nothing
                    // was paid. Not an action: the same player is asked again
                    // with the same priority state (pass count untouched).
                    if (++withdrawnCount > kWithdrawnLimit) { WithdrawnLimitHit(current); return; }
                    continue;
                }

                if (!applied && agent.RepromptsAfterReversal && action is PriorityAction.CastSpell
                    or PriorityAction.ActivateAbility or PriorityAction.ActivateLoyaltyAbility)
                {
                    // CR 732.1 — the engine reversed this player's cast or
                    // activation (it turned out illegal, e.g. the chosen mana
                    // could not pay it) and has told them why. A seat with a person behind it
                    // is asked again, as after a cancel, instead of losing
                    // priority to a forced pass.
                    if (++withdrawnCount > kWithdrawnLimit) { WithdrawnLimitHit(current); return; }
                    continue;
                }

                actionCount++;
                if (applied && countAction() > LoopSafetyNet.ActionLimit)
                {
                    TripSafetyNet($"{LoopSafetyNet.ActionLimit} actions and resolutions without the step ending, last {action.GetType().Name} by {current.Name}", LoopSafetyNet.ActionLimit + 1);
                    return;
                }

                if (!applied)
                {
                    // The proposal was rejected / no-op'd (e.g. an illegal
                    // PlayLand over the CR 305.2 per-turn cap). The action
                    // never happened, so honoring its HoldPriority flag here
                    // would hand priority straight back to the same actor —
                    // and a misbehaving agent that re-proposes the same
                    // illegal action would spin the round to kActionLimit,
                    // flooding the log. Treat a rejected proposal as a pass so
                    // the loop always makes forward progress.
                    _priority.PassPriority();
                }
                else if (HoldsPriority(action))
                {
                    // The action asked to hold priority, or it was a mana
                    // ability (CR 605.3a): the player keeps priority without
                    // a new priority window.
                    _priority.HoldPriority();
                }
                else
                {
                    // CR 117.3c — the player who cast the spell, activated
                    // the ability or took the special action receives
                    // priority afterward (not the active player). The pass
                    // count resets: everyone must pass again in succession
                    // (CR 117.4) before the top object resolves.
                    _priority.HoldPriority();
                    _priority.GivePriority(current);
                }
            }

            if (_stack.IsEmpty)
            {
                return;
            }

            // PLAN 01 — resolve the top object on the async path so its
            // effects can await player prompts. The resolution context's
            // agent is looked up per the resolving object's controller
            // (engine seat agents first, the game's own seats otherwise); the live
            // game context is built for the active player.
            await _stackResolver.ResolveTopAsync(
                _stack,
                ResolveAgentForController,
                MakeContext(activePlayer, activePlayer),
                ct).ConfigureAwait(false);

            if (countAction() > LoopSafetyNet.ActionLimit)
            {
                TripSafetyNet($"{LoopSafetyNet.ActionLimit} actions and resolutions without the step ending", LoopSafetyNet.ActionLimit + 1);
                return;
            }

            // CR 704.1 — check state-based actions immediately after the object
            // resolves, before priority is offered again (the loop restarts a
            // fresh round above, which also checks at its top — but checking
            // here keeps the death tightly coupled to the resolution that
            // caused it, and matches the 704.3 "repeat until none apply" point
            // right after a game event). The SBA service loops internally.
            await CheckStateBasedActionsAsync().ConfigureAwait(false);

            // CR 104.1 / 104.2a — the resolution just performed (plus the SBA
            // sweep) may have ended the game (lethal burn, a drain trigger,
            // empty-library draw). The game ends immediately — do NOT loop
            // back to resolve the rest of the stack: any remaining object
            // would resolve into a player who has already left the game
            // (CR 800.4a) — the exact "Cannot lose life after losing the
            // game" crash this halt exists to prevent.
            if (GameIsOver()) return;

            // Loop back: start a fresh priority round with active player.
        }
    }

    /// <summary>
    /// LoopSafetyNet tripped: end the game as a draw. Every player still in the
    /// game loses at once (CR 104.4a: a draw); CR 104.4b is the rule for an
    /// unstoppable loop. A safety net, not CR 732: it stops a game that no longer
    /// advances so it cannot hang. Published as a LoopSafetyNetTrippedEvent.
    /// </summary>
    private void TripSafetyNet(string what, int actions)
    {
        var message =
            $"Loop safety net tripped on turn {_turnNumberAccessor()}, step {_phaseAccessor()}: {what}. " +
            "The game is ended as a draw (CR 104.4b). This is an engine safety net against a " +
            "runaway loop, not the CR 732 loop shortcut.";
        var depth = _stack.Count;
        var losers = _players.Where(p => !p.HasLost).ToList();
        // The report first (it says why), then the draw: the game is one for
        // every player still in it, who all leave at once (CR 104.4b, 104.5),
        // published like every other departure (SBA 704.5a, a concession) so
        // the game-over gates and clients see it.
        _eventBus?.Publish(new LoopSafetyNetTrippedEvent(message, actions, depth));
        Game.LeaveTheirGame(losers, LeaveReason.Draw, _eventBus);
    }

    /// <summary>
    /// Applies a non-pass priority action. Returns <c>true</c> when the action
    /// committed, <c>false</c> when it was rejected / no-op'd (e.g. an illegal
    /// land over the CR 305.2 cap) so the caller can force a pass instead of
    /// re-handing priority to the proposing actor.
    /// </summary>
    private async Task<bool> ApplyActionAsync(Player actor, PriorityAction action, GameContext ctx, CancellationToken ct)
    {
        switch (action)
        {
            case PriorityAction.PlayLand land:
                if (_activePlayer == null)
                    throw new InvalidOperationException(
                        "PriorityLoop received PlayLand before RunUntilRoundEndsAsync set an active player.");
                {
                    var phase = _phaseAccessor() ?? StepStateType.PreCombatMain;
                    if (!_landDropTracker.CanPlayLand(
                        actor, _activePlayer, phase, _stack.IsEmpty, out var reason))
                    {
                        // CR 305.2 — illegal land proposal. Mirror the
                        // cast/activate paths' swallow-and-log posture so
                        // a misbehaving agent (or an over-eager bot that
                        // doesn't pre-check the per-turn cap) can't crash
                        // the whole turn. The land stays in hand;
                        // HeuristicBotAgent's per-turn failed-proposal
                        // memo will skip it on the next priority opportunity.
                        System.Console.Error.WriteLine(
                            $"PriorityLoop: rejected PlayLand({land.Land.Name}) by {actor.Name}: {reason}");
                        return false;
                    }
                    // #4156 — a land the engine does not implement is not
                    // played (CR 305.1); a modal double-faced card is judged
                    // by the land face it plays (CR 712.3).
                    if (!Majik.Core.CardData.CardImplementation.IsLandPlayable(land.Land, out var notPlayable))
                    {
                        System.Console.Error.WriteLine(
                            $"PriorityLoop: rejected PlayLand({land.Land.Name}) by {actor.Name}: {notPlayable}");
                        return false;
                    }
                    // PLAN 08 — play the land on the async zone-move path so a
                    // prompting ETB replacement on the land (shock-land "pay 2
                    // life") awaits the actor's agent off the resolution context
                    // instead of bridging sync-over-async on the priority thread.
                    var landCtx = ResolutionContext.For(
                        actor, ResolveAgentForController(actor), ctx, chosenTargets: null, ct);
                    await _zoneService.MoveCardToAsync(
                        land.Land, ZoneType.Battlefield, landCtx, controller: actor)
                        .ConfigureAwait(false);
                    _landDropTracker.RecordLandPlayed(actor);
                }
                break;
            case PriorityAction.CastSpell cast:
                if (_castDispatcher == null)
                    throw new InvalidOperationException(
                        "PriorityLoop received CastSpell but no castDispatcher was supplied.");
                // Fix 2 — castDispatcher now returns bool: true = cast committed,
                // false = silently failed (mana payment rejected, card rotated back
                // to hand). Propagate false so ApplyActionAsync returns false and
                // the caller forces PassPriority() instead of spinning the cap.
                return await _castDispatcher(actor, cast, ctx).ConfigureAwait(false);
            case PriorityAction.ActivateAbility activate:
                if (_activateDispatcher == null)
                    throw new InvalidOperationException(
                        "PriorityLoop received ActivateAbility but no activateDispatcher was supplied.");
                // False: refused and reversed, as a refused cast is.
                return await _activateDispatcher(actor, activate, ctx).ConfigureAwait(false);
            case PriorityAction.ActivateLoyaltyAbility loyalty:
                if (_loyaltyDispatcher == null)
                    throw new InvalidOperationException(
                        "PriorityLoop received ActivateLoyaltyAbility but no loyaltyDispatcher was supplied.");
                return await _loyaltyDispatcher(actor, loyalty, ctx).ConfigureAwait(false);
            case PriorityAction.ActivateManaAbility mana:
                if (_manaAbilityDispatcher == null)
                    throw new InvalidOperationException(
                        "PriorityLoop received ActivateManaAbility but no manaAbilityDispatcher was supplied.");
                // CR 605.3a — mana abilities don't use the stack and don't
                // pass priority. The activator handles tapping + adding to
                // pool synchronously; HoldsPriority below keeps the same
                // player on the prompt so they can chain into a cast.
                // CR 605.3a / 701.21a — a cost that sacrifices a permanent the
                // player chooses (Phyrexian Tower, Phyrexian Altar, Gilded
                // Goose) is chosen first, with Cancel (CR 732.1).
                if (mana.Ability is Majik.Core.Abilities.ManaAbility { SacrificeChoiceCost: { } sacrifice } concrete
                    && concrete.CanActivate())
                {
                    await SacrificeCostPrompt.ChooseAsync(sacrifice, (sacrifice as Majik.Core.Costs.ICost)?.Description ?? "add mana", actor, mana.Source,
                        _agents[actor], ctx, ct).ConfigureAwait(false);
                }
                _manaAbilityDispatcher(actor, mana);
                break;
            case PriorityAction.PassAction:
                _priority.PassPriority();
                break;
            default:
                throw new InvalidOperationException($"Unknown action {action.GetType().Name}");
        }

        // Every non-rejection path above committed its action.
        return true;
    }

    /// <summary>
    /// Slice 5a — server-side auto-pass gate. Returns <c>true</c> (with
    /// <see cref="PriorityAction.Pass"/>) when ALL of the following hold:
    /// <list type="number">
    ///   <item>A prefs provider is wired AND it returns a non-null
    ///         <see cref="IAutoPassPrefsView"/> for the current priority
    ///         holder (bot seats return null → never auto-pass; bots
    ///         drive themselves through ChoosePriorityActionAsync).</item>
    ///   <item><see cref="IAutoPassPrefsView.FullControl"/> is false —
    ///         the human is NOT holding the Full Control modifier.</item>
    ///   <item>There is a REASON to auto-pass — either:
    ///         <list type="bullet">
    ///           <item><b>own-top</b>: the current player controls the top
    ///                 object of the stack (their own spell / ability /
    ///                 trigger). CR 117's default is to not respond to your
    ///                 own object. Fires even on a non-dead window, so an
    ///                 untapped land's mana ability no longer forces the
    ///                 caster to manually pass their own spell.</item>
    ///           <item><b>dead window</b>: the priority-kinds builder
    ///                 returns exactly <c>[PassPriorityCommand]</c> (no
    ///                 lands / castable spells / activatable abilities).
    ///                 Single source of truth with the portal's pass-only
    ///                 detection.</item>
    ///         </list></item>
    ///   <item>No phase stop is configured for the active side at the
    ///         current wire phase label. Semantics match the portal's
    ///         <c>shouldAutoPass</c>: <c>"mine"</c> means stop on the
    ///         viewer's own turn; <c>"theirs"</c> on the opponent's.</item>
    /// </list>
    /// A miss on any falls through to the normal
    /// <see cref="IPlayerAgent.ChoosePriorityActionAsync"/> path.
    ///
    /// <para>There is deliberately NO server-side "stack-display beat" gate
    /// here: a genuinely-dead (pass-only) window must auto-pass IMMEDIATELY
    /// so the engine never blocks awaiting a human whose only legal move is
    /// pass. (A prior gate suppressed auto-pass for a brief window after any
    /// stack mutation; because own-top is already exempt, that gate ONLY
    /// ever fired on the dead, not-own-top case — exactly the priority
    /// window where blocking on the human wedged the match permanently when
    /// the client never surfaced an actionable pass-only prompt. The
    /// minimum-display beat is still enforced client-side in the portal
    /// (<c>STACK_MUTATION_DISPLAY_MS</c>), where it is purely cosmetic and
    /// cannot deadlock the engine.)</para>
    ///
    /// <para>Concurrency: the prefs read is a snapshot. A user toggling
    /// FullControl while a window is being evaluated may see at most one
    /// extra auto-pass before the next priority window picks up the new
    /// setting — documented as acceptable in the spec.</para>
    /// </summary>
    private bool TryAutoPass(Player current, GameContext ctx, out PriorityAction autoAction)
    {
        autoAction = PriorityAction.Pass;

        if (_autoPassPrefsProvider == null) return false;

        // Gate 2 — prefs available for this seat (bot seats return null).
        var prefs = _autoPassPrefsProvider(current);
        if (prefs == null) return false;

        // Gate 3 — Full Control suppresses every auto-pass.
        if (prefs.FullControl) return false;

        // Gate 1 — there must be a reason to auto-pass. Two qualify:
        //   (a) own-top: the current player controls the top object of the
        //       stack — their own spell / activated ability / trigger. CR
        //       117's default is to NOT respond to your own object; only
        //       Full Control (Gate 3, above) surfaces it. This fires even
        //       when the window is not "dead": an untapped land keeps a
        //       mana ability legal, which would otherwise defeat the
        //       dead-window gate after every cast and force the caster to
        //       manually pass their own spell.
        //   (b) dead window: the engine narrowed the kinds to PassPriority
        //       only (no lands / castable spells / activatable abilities).
        //       Predicate supplied by Majik.Core.Api (PriorityKinds) so
        //       PriorityLoop stays unaware of the wire command types.
        var ownsTopOfStack = ctx.Stack.Top is { } top
            && ReferenceEquals(top.Controller, current);
        var deadWindow = _isPassOnlyDeadWindow != null && _isPassOnlyDeadWindow(ctx);
        if (!ownsTopOfStack && !deadWindow) return false;

        // Gate 4 — phase stop on the active side at the current phase.
        // PhaseStops keys are wire phase labels (StepStateType.ToString()
        // — "Untap", "Upkeep", "PreCombatMain", …); values are "mine" /
        // "theirs". When the active player IS the viewer (=current), the
        // active side is "mine"; otherwise "theirs".
        var phase = ctx.CurrentPhase;
        if (phase is { } p)
        {
            var phaseLabel = p.ToString();
            if (prefs.PhaseStops.TryGetValue(phaseLabel, out var stopSide))
            {
                var activeSide = ReferenceEquals(ctx.ActivePlayer, current) ? "mine" : "theirs";
                if (string.Equals(stopSide, activeSide, StringComparison.Ordinal))
                {
                    return false;
                }
            }
        }

        // NOTE: there is intentionally no Gate 5 "stack-display beat" here.
        // A dead (pass-only) window must auto-pass immediately rather than
        // block awaiting a human whose only legal move is pass — suppressing
        // the auto-pass for a post-stack-mutation beat wedged the match
        // permanently when the client never surfaced an actionable pass-only
        // prompt (the replay-confirmed dead-window wedge). The display beat
        // remains a purely cosmetic, client-side concern in the portal.
        return true;
    }

    internal GameContext MakeContext(Player self, Player activePlayer)
    {
        var phase = _phaseAccessor();
        // CR 305.2 — surface whether `self` can actually play a land right now,
        // computed from the same LandDropTracker that ApplyActionAsync enforces.
        // Consumers (PriorityKinds, auto-pass gate, bot agents) gate land
        // proposals on this so they don't repeatedly offer a land the loop will
        // only reject (the old over-include flooded logs / spun the round).
        var landPlayAvailable = phase is { } ph
            && _landDropTracker.CanPlayLand(self, activePlayer, ph, _stack.IsEmpty, out _);
        return new(
            self, _players, activePlayer, _turnNumberAccessor(), phase, _stack, landPlayAvailable,
            turnState: _turnStateAccessor?.Invoke())
        {
            SpellDefinitions = _spellDefinitions,
            // CR 702.85a — a resolving effect casts for a player under that
            // player's own context.
            CastWithoutPayingManaCost = _castWithoutPayingManaCost is { } cast
                ? (player, card, ct) => cast(player, card, MakeContext(player, activePlayer), ct)
                : null,
            WhyNotCastWithoutPayingManaCost = _whyNotCastWithoutPayingManaCost is { } why
                ? (player, card) => why(player, card, MakeContext(player, activePlayer))
                : null,
            // #4156 — a card the engine does not implement is not cast.
            RefusesUnimplementedCards = true,
        };
    }

    // PLAN 01 — resolve the agent for a stack object's controller when
    // resolving its effects. Prefer the engine-supplied seat agents (this
    // loop already holds them); fall back to the game's own seats for
    // controllers not in the local map (e.g. tokens / effects that resolve
    // for a player the loop wasn't constructed with).
    private IPlayerAgent? ResolveAgentForController(Player controller)
    {
        if (controller == null) return null;
        if (_agents.TryGetValue(controller, out var seatAgent)) return seatAgent;
        return Majik.Core.Decisions.PlayerDecisions.AgentOf(controller);
    }

    private static void WithdrawnLimitHit(Player actor) =>
        System.Console.Error.WriteLine(
            $"PRIORITY LOOP SAFETY: too many withdrawn casts in one round, actor={actor.Name}. Forcing round end.");

    private static bool HoldsPriority(PriorityAction action) => action switch
    {
        PriorityAction.CastSpell cs => cs.HoldPriority,
        PriorityAction.ActivateAbility a => a.HoldPriority,
        PriorityAction.ActivateLoyaltyAbility la => la.HoldPriority,
        PriorityAction.PlayLand pl => pl.HoldPriority,
        // CR 605.3a — activating a mana ability does not cause the player
        // to pass priority. Implicit hold so the same player gets the next
        // prompt and can spend the mana they just produced.
        PriorityAction.ActivateManaAbility => true,
        _ => false,
    };
}
