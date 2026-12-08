using Majik.Core.Abilities;
using Majik.Core.Api.Commands;
using Majik.Core.Api.Dtos;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.ValueObjects;

namespace Majik.Core.Api;

/// <summary>
/// <see cref="IPlayerAgent"/> that exposes each choice as an awaiting Task.
/// The hosting <see cref="GameFacade"/> calls these from inside the game
/// loop and then waits; the external world (HTTP handler / WebSocket / test)
/// resolves the task by calling <see cref="Submit"/> with a matching command.
///
/// One outstanding prompt at a time. Submitting a command of the wrong kind
/// or from the wrong player throws — the caller is expected to mirror the
/// engine's current expectation.
/// </summary>
public sealed class RemoteAgent : IPlayerAgent
{
    private readonly Player _player;
    private readonly Func<Guid, ICard?>? _cardLookup;
    private readonly Func<Guid, Player?>? _playerLookup;
    private object? _pending;           // TaskCompletionSource<T> for currently-awaited prompt
    private Type[]? _pendingKinds;      // allowed command types (multi for priority)
    // Snapshot of the triggered-ability list the engine handed us at the
    // most recent OrderTriggersAsync prompt. The wire command transports
    // only the StackObjectIds the client picked, so Resolve needs the
    // original list to map IDs back to abilities. Cleared once the prompt
    // resolves (in Submit), or replaced on the next OrderTriggersAsync.
    private IReadOnlyList<ITriggeredAbility>? _pendingTriggerOrder;
    // Engine-supplied candidate list for the most recent library-search
    // prompt (CR 701.19a). Stashed so Submit can validate the picked
    // InstanceId came from the offered set and resolve it back to an
    // ICard. Cleared on prompt resolution; replaced on each new prompt.
    private IReadOnlyList<ICard>? _pendingLibraryCandidates;
    // Engine-supplied peeked-card list for the most recent surveil prompt
    // (CR 701.42). Stashed so Submit can validate that the wire command's
    // partition (ToGraveyard ∪ TopOrder) matches the offered set exactly
    // and resolve each InstanceId back to an ICard. Cleared on prompt
    // resolution; replaced on each new surveil prompt.
    private IReadOnlyList<ICard>? _pendingSurveilPeeked;
    // Engine-supplied peeked-card list for the most recent SCRY prompt
    // (CR 701.20). Mirrors _pendingSurveilPeeked: stashed so Submit can
    // validate the wire ChooseScryCommand's partition (ToBottom ∪ TopOrder)
    // matches the offered set exactly and resolve each InstanceId back to an
    // ICard. Cleared on prompt resolution; replaced on each new scry prompt.
    private IReadOnlyList<ICard>? _pendingScryPeeked;
    // Engine-supplied eligible-card list for the most recent reveal-and-
    // choose prompt (CR 701.15 — Malevolent Rumble, Impulse, Sleight of
    // Hand, See the Unwritten and friends). Stashed so Submit can resolve
    // the picked InstanceId back to an ICard and reject IDs not in the
    // offered eligible subset. Cleared on prompt resolution; replaced on
    // each new reveal prompt.
    private IReadOnlyList<ICard>? _pendingRevealedEligible;
    // Whether the most recent reveal-and-choose prompt is optional ("you
    // may put"). When false the engine treats a null InstanceId as an
    // agent misbehaviour rather than a legal decline (see Resolve). Reset
    // alongside _pendingRevealedEligible.
    private bool _pendingRevealedOptional;
    // CR 103.4 — required number of cards to put on the bottom of the
    // library for the most recent London-mulligan bottom prompt (equals the
    // number of mulligans taken). Stashed so Resolve can validate the wire
    // ChooseCardsToBottomCommand picks exactly this many cards. Cleared on
    // prompt resolution; replaced on each new bottom prompt.
    private int? _pendingBottomCount;
    // PLAN 01 (Slice C) — engine-supplied candidate pool + kind for the most
    // recent unified ChooseAsync prompt. Stashed so Resolve can validate the
    // ChoiceCommand's SelectedInstanceIds came from the offered set and map
    // each back to its candidate object (ICard or Player). Cleared on prompt
    // resolution; replaced on each new ChooseAsync prompt.
    private IReadOnlyList<object>? _pendingChoiceCandidates;
    private ChoiceKind? _pendingChoiceKind;
    // ChoiceRequest bounds for the pending ChoiceCommand: (Optional ? 0 : Min, Max).
    private (int Min, int Max)? _pendingChoiceBounds;
    // ChoiceRequest.Tap: what a tap cost's picks must add up to (CR 702.122a).
    private Majik.Core.Costs.TapRequirement? _pendingChoiceTap;
    // CR 115.4 / 608.2b — engine-resolved legal candidate pool for the most
    // recent ChooseTargetsAsync prompt. The TargetRequest handed to us by the
    // shared targeting pipeline (TargetCollection.CollectAsync) already has its
    // CandidateGatherer / "you control" / type restriction resolved into
    // LegalCandidates; we stash that pool so Resolve can DROP any picked
    // instance id the client smuggled in that is not in the offered set (the
    // CR 608.2b illegality recheck at the agent boundary). Before this, the
    // remote (human) target prompt shipped NO candidate list and accepted any
    // instance id the portal sent — so illegal targets (an opponent's land /
    // any creature for "target land you control", etc.) resolved unchecked.
    // Cleared on prompt resolution; replaced on each new target prompt.
    private IReadOnlyList<object>? _pendingTargetCandidates;
    // #4349 — CR 601.2c: the most targets the pending targets prompt's
    // requirement takes; a ChooseTargetsCommand naming more is refused.
    private int? _pendingTargetMax;
    // CR 601.2d / CR 119.4 — the ordered target tokens (Player / Permanent)
    // for the most recent divide-damage prompt, index-aligned with the engine's
    // slot order. Stashed so Resolve can map each wire allocation back to the
    // right slot by id and build the int[] split the engine expects. Cleared on
    // prompt resolution; replaced on each new divide-damage prompt.
    private IReadOnlyList<object>? _pendingDamageDivisionTargets;
    // CR 700.2 — number of modes offered on the most recent choose-mode prompt,
    // so Resolve can reject an out-of-range ChooseModeCommand.ModeIndex.
    private int? _pendingModeCount;
    // CR 700.2 — per mode, why it can't be chosen (null = choosable), for the
    // pending mode prompt; enforced in Resolve. Null when nothing is enforced.
    private IReadOnlyList<string?>? _pendingModeUnavailable;
    // Per-prompt extra payload (currently: library-search candidates +
    // label, surveil peeked view) surfaced via PendingPayload for
    // GameFacade.BuildPrompt to copy into the wire PromptDto. Null on
    // prompt kinds that need no additional context.
    private PromptPayload? _pendingPayload;
    /// <summary>What a declare-attackers / declare-blockers prompt offered,
    /// kept to check the answer (CR 508.1 / 509.1).</summary>
    private CombatPromptState? _pendingCombat;

    private sealed record CombatPromptState(
        IReadOnlyList<Permanent> Eligible,
        IReadOnlyList<Permanent> Attackers,
        IReadOnlyList<Player> Players,
        Player? Defender,
        Majik.Core.Combat.AttackRestrictionRegistry? Restrictions);

    // The open payment prompt's request: it checks a ChooseMana answer (one
    // that cannot pay is refused and the prompt stays open, #3708) and makes
    // the plan an answer naming only sources stands for.
    private Majik.Core.Payments.PaymentRequest? _pendingPayment;
    // The units of mana the open payment prompt lists, by the key a plan
    // names them with (ManaUnitDto.Key).
    private Dictionary<string, Majik.Core.Mana.ManaUnit> _pendingUnits = new();
    // CR 107.4f — the Phyrexian pips of the open mana prompt's cost, which a
    // ChooseManaCommand names by index to pay with life.
    private IReadOnlyList<Majik.Core.ValueObjects.ManaColor> _pendingPhyrexianPips = Array.Empty<Majik.Core.ValueObjects.ManaColor>();

    public RemoteAgent(
        Player player,
        Func<Guid, ICard?>? cardLookup = null,
        Func<Guid, Player?>? playerLookup = null)
    {
        ArgumentNullException.ThrowIfNull(player);
        _player = player;
        // #4023 — a person's auto-pay does not pay their last life.
        _player.AutoPayKeepsLastLife = true;
        _cardLookup = cardLookup;
        _playerLookup = playerLookup;
    }

    /// <summary>True iff the engine is currently awaiting a command for this agent.</summary>
    public bool HasPending => _pending != null;

    /// <summary>Type the next submitted command must be (null when no prompt outstanding).</summary>
    public IReadOnlyList<Type>? ExpectedCommandKinds => _pendingKinds;

    /// <summary>
    /// Extra payload the engine attached to the currently-outstanding
    /// prompt (e.g. the library-search candidate list +
    /// human-readable kind label). Null on every prompt that needs no
    /// additional context — the priority window, mulligan, X, mode, etc.
    /// Consumed by <see cref="GameFacade"/> when it builds the wire
    /// <see cref="PromptDto"/>.
    /// </summary>
    public PromptPayload? PendingPayload => _pendingPayload;

    /// <summary>Player slot this agent represents.</summary>
    public Player Player => _player;

    /// <summary>Fires every time the agent transitions from idle to
    /// awaiting input. Subscribers (e.g. transport bridges) receive the
    /// list of command types now legal. Resolved synchronously inside
    /// the engine loop — handlers must not block.</summary>
    public event Action<IReadOnlyList<Type>>? PromptRequested;

    public void Submit(GameCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (command.PlayerId != _player.Id)
        {
            throw new InvalidOperationException(
                $"Command targets player {command.PlayerId} but this agent is for player {_player.Id}.");
        }

        lock (_closeLock)
        {
            // CR 104.3a — once a concession closed the seats, nothing is
            // accepted from any player (checked under the same lock Close
            // takes, so a Submit is either wholly before the concession or
            // rejected).
            if (_closed)
            {
                throw new InvalidOperationException(
                    "This seat accepts no further commands: its player conceded, or the game is over.");
            }

            if (_pending == null || _pendingKinds == null)
            {
                throw new InvalidOperationException(
                    "Agent has no pending prompt; nothing to resolve.");
            }

            if (!_pendingKinds.Contains(command.GetType()))
            {
                var expected = string.Join("/", _pendingKinds.Select(t => t.Name));
                throw new InvalidOperationException(
                    $"Engine expected {expected}, got {command.GetType().Name}.");
            }

            // Validate FIRST, against the still-pending prompt. An invalid
            // answer throws here with the prompt, its stashes and its payload
            // untouched, so the client can correct it and the engine keeps
            // waiting on the same prompt (PromptRequested is not re-fired).
            var complete = Resolve(_pending, command, _pendingTriggerOrder, _pendingLibraryCandidates,
                _pendingSurveilPeeked, _pendingScryPeeked, _pendingRevealedEligible, _pendingRevealedOptional,
                _pendingBottomCount, _pendingChoiceCandidates, _pendingChoiceKind, _pendingTargetCandidates,
                _pendingDamageDivisionTargets, _pendingModeCount, _pendingModeUnavailable);

            // Valid: retire the prompt, then hand the engine its answer — still
            // under the lock, so a concurrent Close can't slip in between. The
            // answer only completes a RunContinuationsAsynchronously TCS: no
            // engine code runs here.
            ClearPendingState();
            complete();
        }
    }

    /// <summary>
    /// Validate <paramref name="command"/> against the pending prompt and
    /// translate it into the engine's answer WITHOUT touching the prompt or any
    /// game state. Returns the completion that delivers the answer; the caller
    /// clears the prompt and runs it only after validation succeeded. Throws
    /// <see cref="InvalidOperationException"/> (with the rejection reason) on an
    /// invalid answer, leaving the prompt pending for a corrected one.
    /// </summary>
    private Action Resolve(
        object tcs,
        GameCommand command,
        IReadOnlyList<ITriggeredAbility>? triggerOrder,
        IReadOnlyList<ICard>? libraryCandidates,
        IReadOnlyList<ICard>? surveilPeeked,
        IReadOnlyList<ICard>? scryPeeked,
        IReadOnlyList<ICard>? revealedEligible,
        bool revealedOptional,
        int? bottomCount,
        IReadOnlyList<object>? choiceCandidates,
        ChoiceKind? choiceKind,
        IReadOnlyList<object>? targetCandidates,
        IReadOnlyList<object>? damageDivisionTargets,
        int? modeCount,
        IReadOnlyList<string?>? modeUnavailable)
    {
        Action complete;
        switch (command)
        {
            case PassPriorityCommand:
                complete = Done<PriorityAction>(tcs, PriorityAction.Pass);
                break;
            case PlayLandCommand pl:
                var land = ResolveCard(pl.LandInstanceId);
                // #4156 — CR 305.1: a land the engine does not implement is
                // not played; refused with the reason (a modal double-faced
                // card plays its land face).
                if (MayName(land)
                    && !Majik.Core.CardData.CardImplementation.IsLandPlayable(land, out var landNotPlayable))
                {
                    throw new InvalidOperationException(landNotPlayable);
                }
                // #4940 — CR 305.1 / 305.2: only a land this prompt lists.
                if (_pendingPayload?.LegalActions?.PlayableLandIds.Contains(land.InstanceId) != true)
                {
                    throw NotOffered("Playing", land, "CR 305.1");
                }
                complete = Done<PriorityAction>(tcs, new PriorityAction.PlayLand(land));
                break;
            case CastSpellCommand cs:
                // TargetInstanceIds / XValue / ModeIndex carried in the
                // priority command are NOT consumed by the engine here —
                // SpellCastFlow prompts the agent for those choices via
                // ChooseTargetsAsync / ChooseXAsync / ChooseModeAsync as a
                // separate envelope (CR 601.2b/c/d). Surface them as
                // PriorityAction.CastSpell.Targets anyway so a future opt-in
                // path that pre-resolves targets (kept for bot agents that
                // already build full plans) can use the metadata if needed.
                var card = ResolveCard(cs.CardInstanceId);
                // CR 608.2 — an instant or sorcery the cast dispatcher has no
                // definition for would do nothing; the cast is refused with
                // the reason instead of being accepted and dropped.
                if (MayName(card) && _pendingPriorityContext is { } castCtx
                    && SpellSupport.IsUnsupported(card, _player, castCtx.SpellDefinitions))
                {
                    throw new InvalidOperationException(SpellSupport.NotSupportedMessage(card));
                }
                // #4156 — a card the engine does not implement is not cast:
                // refused with the reason. A named cast option was offered,
                // so it already passed the same check.
                if (cs.CastOptionId is null && MayName(card)
                    && !Majik.Core.CardData.CardImplementation.IsFacePlayable(card, backFace: false, out var castNotPlayable))
                {
                    throw new InvalidOperationException(castNotPlayable);
                }
                // #4940 — CR 601.3 / 601.2b: the cast must be one this prompt
                // lists for this card, never coerced to another cost. Without
                // an option id it is the plain cast: a listed way that pays no
                // alternative or additional cost.
                var option = _pendingCastOptions?.FirstOrDefault(o =>
                    o.Card.InstanceId == cs.CardInstanceId
                    && (cs.CastOptionId is null
                        ? o.Alternative is null && o.Additional is null
                        : o.Id == cs.CastOptionId))
                    ?? throw CastNotOffered(card, cs.CastOptionId);
                var resolvedTargets = cs.TargetInstanceIds.Count == 0
                    ? (IReadOnlyList<object>)Array.Empty<object>()
                    : cs.TargetInstanceIds.Select(id => (object)ResolveCard(id)).ToList();
                complete = Done<PriorityAction>(tcs, cs.CastOptionId is null
                    // A modal double-faced card's face is asked next.
                    ? new PriorityAction.CastSpell(option.Card, resolvedTargets)
                    : new PriorityAction.CastSpell(
                        option.Card, resolvedTargets,
                        AlternativeCost: option.Alternative,
                        AdditionalCosts: option.Additional,
                        MdfcBackFace: option.BackFace));
                break;
            case MulliganCommand m:
                complete = Done<MulliganDecision>(tcs, 
                    m.Keep ? MulliganDecision.Keep : MulliganDecision.Mulligan);
                break;
            case ChooseTargetsCommand t:
            {
                // CR 115.4 / 601.2c / 608.2b — validate every picked instance id
                // against the engine-offered legal candidate pool (resolved
                // upstream by TargetCollection from the TargetRequest's
                // CandidateGatherer / "you control" / type restriction). A pick
                // not in the offered set, or the same object picked twice
                // (CR 601.2c), is ILLEGAL: the answer is rejected with the prompt
                // left pending so the client can answer again — the agent-boundary
                // recheck that stops the portal from smuggling an opponent's land
                // into a "target land you control" slot. When the engine attached no
                // candidate pool (targetCandidates == null — e.g. a request with
                // only a Description string and no machine-readable restriction),
                // fall back to the prior behaviour and resolve the ids as-is so
                // we don't over-filter requests whose legality we can't express.
                // #4349 — CR 601.2c: no more targets than the requirement
                // takes ("up to one" is at most one). Refused with the prompt
                // left open. Fewer than its minimum is left to the engine,
                // which reverses an under-targeted cast or activation (CR
                // 601.2c, 602.2b, 732.1); zero for "up to" is legal.
                if (_pendingTargetMax is int maxTargets && t.TargetInstanceIds.Count > maxTargets)
                {
                    throw new InvalidOperationException(
                        $"ChooseTargetsCommand named {t.TargetInstanceIds.Count} targets; this requirement " +
                        $"takes at most {maxTargets} (CR 601.2c).");
                }
                IReadOnlyList<object> resolved;
                if (targetCandidates == null)
                {
                    resolved = t.TargetInstanceIds
                        .Select(id => (object)ResolveCard(id)).ToList();
                }
                else
                {
                    var picked = new List<object>(t.TargetInstanceIds.Count);
                    foreach (var id in t.TargetInstanceIds)
                    {
                        var match = targetCandidates
                            .FirstOrDefault(c => CandidateMatchesId(c, id));
                        if (match == null)
                        {
                            throw new InvalidOperationException(
                                $"ChooseTargetsCommand selected instance {id}, which is not in the " +
                                "offered legal-target set (CR 601.2c / 608.2b).");
                        }
                        if (picked.Any(p => ReferenceEquals(p, match)))
                        {
                            throw new InvalidOperationException(
                                $"ChooseTargetsCommand selected instance {id} more than once (CR 601.2c).");
                        }
                        picked.Add(match);
                    }
                    resolved = picked;
                }
                complete = Done<IReadOnlyList<object>>(tcs, resolved);
                break;
            }
            case ChooseXCommand x:
                // CR 107.3 / 601.2b — X is announced as a number 0 or greater.
                if (x.X < 0)
                {
                    throw new InvalidOperationException($"ChooseXCommand X can't be negative (got {x.X}).");
                }
                complete = Done<int>(tcs, x.X);
                break;
            case ChooseModeCommand mc:
                // CR 700.2 — the chosen mode must be one of the offered modes.
                if (modeCount is int modes && (mc.ModeIndex < 0 || mc.ModeIndex >= modes))
                {
                    throw new InvalidOperationException(
                        $"ChooseModeCommand mode index {mc.ModeIndex} is out of range (0..{modes - 1}).");
                }
                RejectUnavailableMode(mc.ModeIndex, modeUnavailable);
                complete = Done<int>(tcs, mc.ModeIndex);
                break;
            case ChooseManaCommand mp:
            {
                var request = _pendingPayment;
                Majik.Core.Payments.PaymentAnswer answer;
                Majik.Core.Costs.ManaPaymentProblem? problem;
                if (mp.Plan is { } planDto && request is not null)
                {
                    // CR 601.2g-h — the player's own plan: checked whole, as
                    // the payment will check it.
                    answer = Majik.Core.Payments.PaymentAnswer.Of(ToPlan(planDto, request));
                    problem = request.Check(answer);
                }
                else
                {
                    var sources = mp.SourceInstanceIds.Select(ResolveCard).ToList();
                    // #3885 — CR 601.2b: pips not named are paid with mana;
                    // the engine never spends a person's life unasked.
                    var life = PhyrexianLifeColors(mp.PhyrexianLifePips)
                        ?? (_pendingPhyrexianPips.Count > 0 ? Array.Empty<Majik.Core.ValueObjects.ManaColor>() : null);
                    problem = request?.CheckSources(sources, life);
                    answer = request is null || (sources.Count == 0 && life is null)
                        ? Majik.Core.Payments.PaymentAnswer.Proposed
                        : request.AnswerFrom(sources, life);
                }
                // CR 601.2g — an answer that cannot pay is refused with the
                // reason and the mana prompt stays open (nothing is tapped).
                if (problem is { } why)
                {
                    throw new ManaPaymentRefusedException(ToDto(why));
                }
                _pendingPayment = null;
                complete = Done<Majik.Core.Payments.PaymentAnswer>(tcs, answer);
                break;
            }
            case CancelCastCommand when tcs is not TaskCompletionSource<Majik.Core.Payments.PaymentAnswer>:
                // CR 601.2 / 732.1 — backing out at a mode, X or targets
                // prompt of a cast: the agent throws CastCancelledException
                // and the cast flow reverses the cast as it does an illegal
                // one. Only cast prompts list CancelCastCommand (checked by
                // _pendingKinds in Submit).
                complete = FailWithCancel(tcs);
                break;
            case CancelCastCommand:
                // CR 601.2 / CR 727 — bailing out of a cast at the cost-
                // payment step. Surface the Cancelled sentinel so the
                // dispatch site can refund any pool-deducted mana and
                // leave the spell in hand. Validity of the prompt context
                // (must be a ChooseManaCommand awaiting) is enforced by
                // _pendingKinds in Submit — a CancelCastCommand sent at
                // any other prompt is rejected before reaching here.
                _pendingPayment = null;
                complete = Done<Majik.Core.Payments.PaymentAnswer>(tcs, Majik.Core.Payments.PaymentAnswer.Cancelled);
                break;
            case ActivateManaAbilityCommand ama:
            {
                // CR 605 — translate the wire command into the engine's
                // PriorityAction.ActivateManaAbility. The prompt lists each
                // permanent whose mana ability can be activated now (#4940);
                // the colour picks among that permanent's mana abilities.
                var source = ResolveCard(ama.PermanentInstanceId);
                RequireOfferedAbility(source, Guid.Empty, PriorityLegalActions.ManaKind);
                var permanent = (Permanent)source;
                var manaAbilities = permanent.Abilities.OfType<IManaAbility>().ToList();
                var chosen = PickManaAbility(permanent, manaAbilities, ama.Color);
                complete = Done<PriorityAction>(tcs, 
                    new PriorityAction.ActivateManaAbility(permanent, chosen));
                break;
            }
            case ActivateAbilityCommand aac:
            {
                // CR 602 — only an ability this prompt lists (#4940): who
                // controls or owns the source, the zone the ability works
                // from, timing, costs and targets are all in that list.
                var source = ResolveCard(aac.PermanentInstanceId);
                RequireOfferedAbility(source, aac.AbilityId, PriorityLegalActions.ActivatedKind);
                var ability = source.Abilities
                    .OfType<IActivatedAbility>()
                    .First(a => a is not IManaAbility && a.Id == aac.AbilityId);
                // Targets are not pre-resolved here — the activation flow
                // re-prompts via ChooseTargetsAsync (mirrors the
                // CastSpellCommand posture above; CR 602.1b chooses targets
                // as part of activation, not the priority command).
                complete = Done<PriorityAction>(tcs, 
                    new PriorityAction.ActivateAbility(ability, Array.Empty<object>()));
                break;
            }
            case ActivateLoyaltyAbilityCommand lac:
            {
                // CR 606 — only a loyalty ability this prompt lists (#4940).
                var source = ResolveCard(lac.PermanentInstanceId);
                RequireOfferedAbility(source, lac.LoyaltyAbilityId, PriorityLegalActions.LoyaltyKind);
                var loyaltyAbility = source.Abilities
                    .OfType<LoyaltyAbility>()
                    .First(a => a.Id == lac.LoyaltyAbilityId);
                // Targets are not pre-resolved here — DispatchLoyalty re-prompts
                // via ChooseTargetsAsync (CR 602.2b; mirrors ActivateAbilityCommand).
                complete = Done<PriorityAction>(tcs, 
                    new PriorityAction.ActivateLoyaltyAbility(loyaltyAbility, Array.Empty<object>()));
                break;
            }
            case OrderTriggersCommand ot:
                // CR 603.3b — APNAP-controller orders their own simultaneous
                // triggers onto the stack. The wire command carries only
                // stack-object IDs; map each back to the ability handed to
                // us by the engine at prompt time. Same shape as
                // DeclareAttackersCommand (PR #154) and MulliganCommand
                // (PR #147): translate the wire DTO into the engine's
                // expected payload (here IReadOnlyList<ITriggeredAbility>).
                if (triggerOrder == null)
                {
                    throw new InvalidOperationException(
                        "OrderTriggersCommand resolved without a pending trigger order.");
                }
                // One id per trigger INSTANCE (TriggerEntryIds): the same ability
                // that triggered twice appears twice under distinct ids.
                var entryIds = TriggerEntryIds(triggerOrder);
                var byId = new Dictionary<Guid, ITriggeredAbility>(entryIds.Count);
                for (var i = 0; i < entryIds.Count; i++) byId[entryIds[i]] = triggerOrder[i];
                var orderedTriggers = new List<ITriggeredAbility>(ot.StackObjectIdsInOrder.Count);
                var listed = new HashSet<Guid>();
                foreach (var id in ot.StackObjectIdsInOrder)
                {
                    if (!byId.TryGetValue(id, out var ability))
                    {
                        throw new InvalidOperationException(
                            $"OrderTriggersCommand referenced unknown stack object {id}.");
                    }
                    // CR 603.3b — each trigger goes on the stack exactly once; a
                    // duplicated id would otherwise pass the count check while
                    // silently dropping another trigger.
                    if (!listed.Add(id))
                    {
                        throw new InvalidOperationException(
                            $"OrderTriggersCommand listed stack object {id} more than once.");
                    }
                    orderedTriggers.Add(ability);
                }
                if (orderedTriggers.Count != triggerOrder.Count)
                {
                    throw new InvalidOperationException(
                        $"OrderTriggersCommand listed {orderedTriggers.Count} triggers " +
                        $"but engine expected {triggerOrder.Count}.");
                }
                complete = Done<IReadOnlyList<ITriggeredAbility>>(tcs, orderedTriggers);
                break;
            case DeclareAttackersCommand atk:
                complete = Done<CombatPlan>(tcs, BuildCombatPlan(atk));
                break;
            case DeclareBlockersCommand blk:
                complete = Done<BlockPlan>(tcs, BuildBlockPlan(blk));
                break;
            case ChooseSurveilCommand sc:
            {
                // CR 701.42 — partition the peeked top-N into graveyard /
                // top-order buckets and ship a SurveilDecision back to the
                // engine. Validate that the wire payload covers the peeked
                // set exactly once (no duplicates, no extras, no missing
                // peeked card) so the client can't smuggle library order
                // beyond what the engine offered.
                if (surveilPeeked == null)
                {
                    throw new InvalidOperationException(
                        "ChooseSurveilCommand resolved without a pending peeked-card list.");
                }
                var surveilById = surveilPeeked.ToDictionary(c => c.InstanceId);
                var seen = new HashSet<Guid>();
                var toGy = new List<ICard>(sc.ToGraveyardInstanceIds.Count);
                foreach (var id in sc.ToGraveyardInstanceIds)
                {
                    if (!surveilById.TryGetValue(id, out var gyCard))
                        throw new InvalidOperationException(
                            $"ChooseSurveilCommand ToGraveyard references unknown instance {id}.");
                    if (!seen.Add(id))
                        throw new InvalidOperationException(
                            $"ChooseSurveilCommand listed instance {id} more than once.");
                    toGy.Add(gyCard);
                }
                var top = new List<ICard>(sc.TopOrderInstanceIds.Count);
                foreach (var id in sc.TopOrderInstanceIds)
                {
                    if (!surveilById.TryGetValue(id, out var topCard))
                        throw new InvalidOperationException(
                            $"ChooseSurveilCommand TopOrder references unknown instance {id}.");
                    if (!seen.Add(id))
                        throw new InvalidOperationException(
                            $"ChooseSurveilCommand listed instance {id} more than once.");
                    top.Add(topCard);
                }
                if (seen.Count != surveilPeeked.Count)
                {
                    throw new InvalidOperationException(
                        $"ChooseSurveilCommand partitioned {seen.Count} cards but engine peeked {surveilPeeked.Count}.");
                }
                complete = Done<SurveilAction.SurveilDecision>(tcs, 
                    new SurveilAction.SurveilDecision(toGy, top));
                break;
            }
            case ChooseScryCommand scry:
            {
                // CR 701.20 — partition the peeked top-N into bottom /
                // top-order buckets and ship a ScryDecision back to the engine.
                // Validate the wire payload covers the peeked set exactly once
                // (no duplicates, no extras, no missing peeked card) — mirrors
                // the ChooseSurveilCommand validation ("bottom" replaces
                // "graveyard").
                if (scryPeeked == null)
                {
                    throw new InvalidOperationException(
                        "ChooseScryCommand resolved without a pending peeked-card list.");
                }
                var scryById = scryPeeked.ToDictionary(c => c.InstanceId);
                var scrySeen = new HashSet<Guid>();
                var toBottom = new List<ICard>(scry.ToBottomInstanceIds.Count);
                foreach (var id in scry.ToBottomInstanceIds)
                {
                    if (!scryById.TryGetValue(id, out var bottomCard))
                        throw new InvalidOperationException(
                            $"ChooseScryCommand ToBottom references unknown instance {id}.");
                    if (!scrySeen.Add(id))
                        throw new InvalidOperationException(
                            $"ChooseScryCommand listed instance {id} more than once.");
                    toBottom.Add(bottomCard);
                }
                var scryTop = new List<ICard>(scry.TopOrderInstanceIds.Count);
                foreach (var id in scry.TopOrderInstanceIds)
                {
                    if (!scryById.TryGetValue(id, out var topCard))
                        throw new InvalidOperationException(
                            $"ChooseScryCommand TopOrder references unknown instance {id}.");
                    if (!scrySeen.Add(id))
                        throw new InvalidOperationException(
                            $"ChooseScryCommand listed instance {id} more than once.");
                    scryTop.Add(topCard);
                }
                if (scrySeen.Count != scryPeeked.Count)
                {
                    throw new InvalidOperationException(
                        $"ChooseScryCommand partitioned {scrySeen.Count} cards but engine peeked {scryPeeked.Count}.");
                }
                complete = Done<ScryAction.ScryDecision>(tcs, 
                    new ScryAction.ScryDecision(toBottom, scryTop));
                break;
            }
            case ChooseCardNameCommand cn:
            {
                // #3983, CR 201.3 — any card's name; a land's name when the
                // prompt says "nonland" is refused (prompt left pending).
                var view = _pendingPayload?.CardNameView
                    ?? throw new InvalidOperationException("ChooseCardNameCommand resolved without a pending card-name prompt.");
                var name = Majik.Core.CardData.CardNameChoice.Nameable(cn.Name, view.NonlandOnly)
                    ?? throw new InvalidOperationException(view.NonlandOnly
                        ? $"'{cn.Name}' is not the name of a nonland card."
                        : $"'{cn.Name}' is not the name of a card.");
                complete = Done<string>(tcs, name);
                break;
            }
            case ChooseYesNoCommand yn:
                // CR 117.x / 605.1 — translate the wire bool answer back
                // to the engine's TaskCompletionSource<bool>. Submit()
                // already enforced _pendingKinds so we know the caller
                // intended this prompt; nothing further to validate.
                complete = Done<bool>(tcs, yn.Answer);
                break;
            case ChooseDamageDivisionCommand dd:
            {
                // CR 601.2d / CR 119.4 — map the wire per-target allocations
                // back to the ENGINE'S slot order (the order we shipped on the
                // DamageDivisionViewDto), keyed by target id, so the client's
                // row order doesn't matter. Any target the client omitted is
                // filled with 0; the downstream DamageDivisionDefaults.Normalize
                // (run by SpellCastFlow / the trigger dispatch seam) then clamps
                // each ≥1 and reconciles to the printed total — so a malformed
                // wire payload can never deal more or fewer than the printed
                // damage. We deliberately do NOT throw on an unknown / duplicate
                // id here (unlike the surveil partition): a buggy client must
                // not be able to crash a live match, and the normaliser already
                // guarantees a legal split.
                if (damageDivisionTargets == null)
                {
                    throw new InvalidOperationException(
                        "ChooseDamageDivisionCommand resolved without a pending target list.");
                }
                var amountById = new Dictionary<Guid, int>();
                foreach (var alloc in dd.Allocations)
                {
                    // Last-write-wins on a duplicated id (the normaliser still
                    // makes the final split legal regardless).
                    amountById[alloc.TargetId] = alloc.Amount;
                }
                var split = new int[damageDivisionTargets.Count];
                for (var i = 0; i < damageDivisionTargets.Count; i++)
                {
                    var id = DamageDivisionTargetId(damageDivisionTargets[i]);
                    split[i] = amountById.TryGetValue(id, out var amount) ? amount : 0;
                }
                complete = Done<IReadOnlyList<int>>(tcs, split);
                break;
            }
            case ChooseFromRevealedCommand cr:
            {
                // CR 701.15 — translate the wire command into the ICard the
                // engine's reveal-and-choose effect expects, or null for
                // "decline" (only legal when the prompt was optional OR
                // the eligible set was empty). Verify the pick is from the
                // engine-offered eligible subset so the client can't smuggle
                // an arbitrary revealed-but-ineligible card past the filter.
                //
                // An InstanceId not in the eligible set, or no pick on a
                // mandatory prompt with eligible cards, is rejected with the
                // prompt left pending (the client answers again; a rejected
                // answer no longer wedges the game). No pick is legal when the
                // prompt is optional or nothing is eligible — a mandatory clause
                // can't force a pick from nothing.
                if (revealedEligible == null)
                {
                    throw new InvalidOperationException(
                        "ChooseFromRevealedCommand resolved without a pending eligible-card list.");
                }
                ICard? picked = null;
                if (cr.InstanceId is Guid pickedId)
                {
                    picked = revealedEligible.FirstOrDefault(c => c.InstanceId == pickedId);
                    if (picked == null)
                    {
                        throw new InvalidOperationException(
                            $"ChooseFromRevealedCommand selected instance {pickedId}, which is not in the offered eligible list.");
                    }
                }
                else if (!revealedOptional && revealedEligible.Count > 0)
                {
                    throw new InvalidOperationException(
                        "ChooseFromRevealedCommand must pick a card: the prompt is mandatory and eligible cards exist.");
                }
                complete = Done<ICard?>(tcs, picked);
                break;
            }
            case ChooseLibraryPickCommand lp:
            {
                // CR 701.19a — translate the wire command into the
                // ICard the engine's search effect expects, or null for
                // "find nothing". Verify the pick is from the engine-
                // offered candidate set so the client can't smuggle a
                // pick of an arbitrary library card (which would bypass
                // the search predicate — e.g. tutoring a non-green card
                // for Green Sun's Zenith). Submit() already enforced
                // _pendingKinds, so we know libraryCandidates was set
                // when this prompt fired.
                if (libraryCandidates == null)
                {
                    throw new InvalidOperationException(
                        "ChooseLibraryPickCommand resolved without a pending candidate list.");
                }
                ICard? picked = null;
                if (lp.SelectedInstanceId is Guid id)
                {
                    picked = libraryCandidates.FirstOrDefault(c => c.InstanceId == id);
                    if (picked == null)
                    {
                        throw new InvalidOperationException(
                            $"ChooseLibraryPickCommand selected instance {id} is not in the offered candidate list.");
                    }
                }
                complete = Done<ICard?>(tcs, picked);
                break;
            }
            case ChooseCardsToBottomCommand cb:
            {
                // CR 103.4 — after a London mulligan the player puts N cards
                // on the bottom of their library, where N = mulligans taken.
                // Resolve each wire instance id to an ICard, then validate the
                // pick before applying ANYTHING (no partial application):
                //   1. the count must equal the required bottom count for the
                //      pending prompt (the portal gates to exactly N; this is
                //      server-side defence — surfaces as 400 invalid-command);
                //   2. every chosen card must currently be in the player's hand
                //      (the client can't smuggle a card from another zone onto
                //      the bottom of the library).
                // Pre-fix this command had no case here and fell through to the
                // default throw, which MatchService turned into HTTP 400
                // invalid-command — the mulligan flow (MulliganController
                // awaiting ChooseCardsToBottomAsync) never completed and the
                // game stuck.
                if (bottomCount is not int required)
                {
                    throw new InvalidOperationException(
                        "ChooseCardsToBottomCommand resolved without a pending bottom count.");
                }
                if (cb.CardInstanceIds.Count != required)
                {
                    throw new InvalidOperationException(
                        $"ChooseCardsToBottomCommand listed {cb.CardInstanceIds.Count} cards " +
                        $"but the player must put exactly {required} on the bottom.");
                }
                var chosen = new List<ICard>(cb.CardInstanceIds.Count);
                foreach (var id in cb.CardInstanceIds)
                {
                    var resolved = ResolveCard(id);
                    if (!_player.Zones.Hand.ContainsCard(resolved))
                    {
                        throw new InvalidOperationException(
                            $"ChooseCardsToBottomCommand card {id} is not in the player's hand.");
                    }
                    // CR 103.5 — N different cards: a card named twice would
                    // meet the count and put fewer cards on the bottom.
                    if (chosen.Any(c => ReferenceEquals(c, resolved)))
                    {
                        throw new InvalidOperationException(
                            $"ChooseCardsToBottomCommand listed card {id} more than once (CR 103.5).");
                    }
                    chosen.Add(resolved);
                }
                complete = Done<IReadOnlyList<ICard>>(tcs, chosen);
                break;
            }
            case ChoiceCommand choice:
            {
                // PLAN 01 (Slice C) — unified declarative choice. Validate the
                // submitted Kind matches the outstanding prompt, then map each
                // SelectedInstanceId back to its offered candidate object
                // (ICard by InstanceId, Player by Id). An id not offered, an id
                // named twice, or a pick count outside the request's bounds is
                // rejected with the prompt left pending.
                if (choiceCandidates == null || choiceKind == null)
                {
                    throw new InvalidOperationException(
                        "ChoiceCommand resolved without a pending choice context.");
                }
                if (!string.Equals(choice.Kind, choiceKind.Value.ToString(), StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        $"ChoiceCommand kind '{choice.Kind}' does not match the pending '{choiceKind.Value}' prompt.");
                }

                IReadOnlyList<object> result;
                if (choiceKind.Value == ChoiceKind.YesNo)
                {
                    // Yes = any selected id OR the explicit flag; No = empty.
                    var yes = choice.YesNo || choice.SelectedInstanceIds.Count > 0;
                    result = yes
                        ? (choiceCandidates.Count > 0
                            ? new[] { choiceCandidates[0] }
                            : new object[] { true })
                        : Array.Empty<object>();
                }
                else
                {
                    var picked = new List<object>(choice.SelectedInstanceIds.Count);
                    foreach (var id in choice.SelectedInstanceIds)
                    {
                        // Match on the same ids shipped on PromptDto.ChoiceOptions
                        // (value sentinels carry a positional synthetic id).
                        object? match = null;
                        for (var i = 0; i < choiceCandidates.Count && match == null; i++)
                        {
                            if (ChoiceOptionId(choiceCandidates[i], i) == id) match = choiceCandidates[i];
                        }
                        if (match == null)
                        {
                            throw new InvalidOperationException(
                                $"ChoiceCommand selected {id}, which is not in the offered candidate set.");
                        }
                        if (picked.Any(p => ReferenceEquals(p, match)))
                        {
                            throw new InvalidOperationException(
                                $"ChoiceCommand selected {id} more than once.");
                        }
                        picked.Add(match);
                    }
                    // ChoiceRequest.Min / Max. An optional choice may pick none;
                    // a minimum larger than the pool needs only the whole pool
                    // (choose as many as possible).
                    if (_pendingChoiceBounds is var (min, max))
                    {
                        var required = Math.Min(min, choiceCandidates.Count);
                        if (picked.Count < required || picked.Count > max)
                        {
                            throw new InvalidOperationException(
                                $"ChoiceCommand picked {picked.Count}; it must pick between {required} and {max}.");
                        }
                    }
                    foreach (var p in picked)
                    {
                        if (p is int modeIdx) RejectUnavailableMode(modeIdx, modeUnavailable);
                    }
                    // CR 601.2h — a tap cost paid in part is not paid.
                    if (_pendingChoiceTap?.Refusal(picked.OfType<Permanent>().ToList()) is { } refusal)
                    {
                        throw new InvalidOperationException(refusal);
                    }
                    result = picked;
                }
                complete = Done<IReadOnlyList<object>>(tcs, result);
                break;
            }
            default:
                throw new InvalidOperationException($"Unhandled command {command.GetType().Name}.");
        }
        return complete;
    }

    // Bind the validated answer to the prompt's TaskCompletionSource now (the
    // value is already computed) and deliver it later, after Submit has cleared
    // the prompt — so nothing is mutated unless validation passed.
    private static Action FailWithCancel(object tcs) => tcs switch
    {
        TaskCompletionSource<int> t => () => t.SetException(new CastCancelledException()),
        TaskCompletionSource<IReadOnlyList<object>> t => () => t.SetException(new CastCancelledException()),
        TaskCompletionSource<IReadOnlyList<int>> t => () => t.SetException(new CastCancelledException()),
        _ => throw new InvalidOperationException("CancelCastCommand is not accepted at this prompt."),
    };

    /// <summary>CR 601.2 / 602.2b — this player is announcing a spell or
    /// ability right now (<see cref="GameContext.IsAnnouncing"/>), so a prompt
    /// of it may be cancelled.</summary>
    private bool CastInProgress(GameContext? ctx) => ctx?.IsAnnouncing(_player) == true;

    private static Type[] WithCancel(bool cancellable, Type kind) =>
        cancellable ? new[] { kind, typeof(CancelCastCommand) } : new[] { kind };

    /// <summary>CR 732.1 — shown once, on this player's next prompt.</summary>
    public void NotifyActionReversed(string reason)
    {
        lock (_closeLock) _notice = reason;
    }

    private string? _notice;

    private static Action Done<T>(object tcs, T value)
    {
        var typed = (TaskCompletionSource<T>)tcs;
        return () => typed.SetResult(value);
    }

    // Synthetic ids for value options ("MAJIKOPT" + index): stable per prompt,
    // derived from the option's position, and never drawn from the game's id
    // source (so they don't perturb deterministic replay ids).
    private static readonly byte[] SyntheticOptionTail = "MAJIKOPT"u8.ToArray();

    /// <summary>The id a <see cref="ChoiceCommand"/> sends for the option at
    /// <paramref name="index"/>: the card's instance id, the player's id, the
    /// stack spell's id, or a synthetic positional id for a value sentinel.</summary>
    private Guid ChoiceOptionId(object candidate, int index) => candidate switch
    {
        ICard card => StateSnapshotter.IdFor(card, _player),
        Player player => player.Id,
        Majik.Core.Spells.ISpell spell => spell.Id,
        _ => new Guid(index + 1, 0, 0, SyntheticOptionTail),
    };

    private ChoiceOptionDto DescribeChoiceOption(object candidate, int index, Func<object, string?>? label)
    {
        // CR 708.2 / 406.3 — a label made from the card could name one this
        // player may not look at.
        var shown = candidate is Majik.Core.Spells.ISpell { Card: var spellCard } ? spellCard : candidate as ICard;
        var custom = StateSnapshotter.IsFaceDownTo(shown, _player) ? null : label?.Invoke(candidate);
        return candidate switch
        {
            ICard card => new ChoiceOptionDto(ChoiceOptionId(card, index), "Card", custom ?? StateSnapshotter.DisplayName(card, _player)),
            Player player => new ChoiceOptionDto(player.Id, "Player", custom ?? player.Name),
            Majik.Core.Spells.ISpell spell => new ChoiceOptionDto(spell.Id, "Spell", custom ?? StateSnapshotter.DisplayName(spell.Card, _player)),
            _ => new ChoiceOptionDto(ChoiceOptionId(candidate, index), "Value", custom ?? candidate.ToString() ?? ""),
        };
    }

    // PLAN 01 (Slice C) — match a ChoiceCommand instance id to a candidate
    // object (cards carry InstanceId, players carry Id).
    private bool CandidateMatchesId(object candidate, Guid id) => candidate switch
    {
        ICard card => StateSnapshotter.IdFor(card, _player) == id,
        Player player => player.Id == id,
        Majik.Core.Stack.IStackObject stackObject => stackObject.Id == id,
        _ => false,
    };

    // CR 601.2d — the wire id for a divide-damage target token: a permanent /
    // card target rides on the id this player knows it by; a player target on
    // its Player.Id.
    private Guid DamageDivisionTargetId(object target) => target switch
    {
        ICard card => StateSnapshotter.IdFor(card, _player),
        Player player => player.Id,
        _ => Guid.Empty,
    };

    // CR 601.2d — human-readable label for a divide-damage target row.
    private static string DamageDivisionTargetName(object target, Player viewer) => target switch
    {
        ICard card => StateSnapshotter.DisplayName(card, viewer),
        Player player => player.Name,
        _ => "(unknown)",
    };

    /// <summary>
    /// CR 605 — pick which mana ability on <paramref name="permanent"/> the
    /// wire command's colour code (W/U/B/R/G/C) maps to. Empty string
    /// resolves to the sole ability when there is exactly one; otherwise
    /// requires an exact colour match. Throws if no ability produces the
    /// requested colour or if the empty-string shortcut is ambiguous.
    /// </summary>
    private static IManaAbility PickManaAbility(
        Permanent permanent,
        IReadOnlyList<IManaAbility> abilities,
        string color)
    {
        if (string.IsNullOrEmpty(color))
        {
            if (abilities.Count == 1) return abilities[0];
            throw new InvalidOperationException(
                $"Permanent {permanent.Name} has {abilities.Count} mana abilities; " +
                "ActivateManaAbilityCommand.Color is required to disambiguate.");
        }

        var normalized = color.Trim().ToUpperInvariant();
        var matches = abilities.Where(a => ManaAbilityProducesColor(a, normalized)).ToList();
        if (matches.Count == 0)
        {
            throw new InvalidOperationException(
                $"Permanent {permanent.Name} has no mana ability producing {{{normalized}}}.");
        }
        return matches[0];
    }

    /// <summary>Single-symbol colour-of-produced-mana test used by
    /// <see cref="PickManaAbility"/>. Only the five WUBRG colours plus C
    /// (colourless, modelled as Generic) are supported in v1.</summary>
    private static bool ManaAbilityProducesColor(IManaAbility ability, string color)
    {
        var mc = ability.ManaGenerated;
        if (mc == null) return false;
        return color switch
        {
            "W" => mc.White > 0,
            "U" => mc.Blue > 0,
            "B" => mc.Black > 0,
            "R" => mc.Red > 0,
            "G" => mc.Green > 0,
            // {C} is currently stored under Generic (see ManaCost.Parse).
            "C" => mc.Generic > 0 && mc.White == 0 && mc.Blue == 0
                && mc.Black == 0 && mc.Red == 0 && mc.Green == 0,
            _ => false,
        };
    }

    private ICard ResolveCard(Guid id)
    {
        if (_cardLookup == null)
        {
            throw new InvalidOperationException(
                "RemoteAgent has no card lookup; cannot resolve card instance ID.");
        }

        return _cardLookup(id)
            ?? throw new InvalidOperationException($"No card found for instance {id}.");
    }

    /// <summary>Whether a refusal may say which card was named: one of the
    /// player's own cards that they can see. A command can carry any id, so a
    /// card in a library or in another player's hand is never named back.</summary>
    private bool MayName(ICard card) =>
        card.Zone == Majik.Core.Zones.ZoneType.Battlefield
            ? ReferenceEquals(card.Controller, _player)
            : ReferenceEquals(card.Owner, _player)
                && card.Zone is Majik.Core.Zones.ZoneType.Hand or Majik.Core.Zones.ZoneType.Graveyard;

    // #4940 — CR 601.3 / 305.1 / 602.2: the engine does not trust a command
    // that names a card. What may be done now is the list this prompt was
    // built from (PromptDto.LegalActions); nothing else is accepted.
    private InvalidOperationException NotOffered(string what, ICard card, string rule, string? why = null) =>
        new($"{what} {(MayName(card) ? card.Name : "that card")} is not offered on this prompt ({rule})"
            + (why is null ? "." : $": {why}."));

    private InvalidOperationException CastNotOffered(ICard card, string? optionId)
    {
        var listed = _pendingCastOptions?.Where(o => o.Card.InstanceId == card.InstanceId)
            .Select(o => $"'{o.Id}'").ToList();
        return NotOffered(
            optionId is null ? "Casting" : $"Cast option '{optionId}' for", card, "CR 601.3",
            listed is { Count: > 0 } ? $"its listed cast options are {string.Join(", ", listed)}" : null);
    }

    private void RequireOfferedAbility(ICard source, Guid abilityId, string kind)
    {
        var legal = _pendingPayload?.LegalActions;
        if (legal?.ActivatableAbilities.Any(a => a.PermanentInstanceId == source.InstanceId
                && a.AbilityId == abilityId && a.Kind == kind) == true)
        {
            return;
        }
        var why = MayName(source)
            ? legal?.UnavailableAbilities?.FirstOrDefault(u =>
                u.PermanentInstanceId == source.InstanceId && u.AbilityId == abilityId)?.Reason
            : null;
        throw NotOffered($"That {kind.ToLowerInvariant()} ability of", source, "CR 602.2, 605.3a, 606.3", why);
    }

    /// <summary>The command kinds that answer a listed action.</summary>
    private static IEnumerable<Type> KindsListed(LegalActionsDto? legal)
    {
        if (legal is null) yield break;
        if (legal.PlayableLandIds.Count > 0) yield return typeof(PlayLandCommand);
        if (legal.CastableCardIds.Count > 0) yield return typeof(CastSpellCommand);
        foreach (var kind in legal.ActivatableAbilities.Select(a => a.Kind).Distinct())
        {
            yield return kind switch
            {
                PriorityLegalActions.ManaKind => typeof(ActivateManaAbilityCommand),
                PriorityLegalActions.LoyaltyKind => typeof(ActivateLoyaltyAbilityCommand),
                _ => typeof(ActivateAbilityCommand),
            };
        }
    }

    /// <summary>
    /// Layer service used by <see cref="PriorityLegalActions"/> to discover
    /// layer-granted / retyped mana abilities (CR 305.6). Set by
    /// <see cref="GameFacade"/>; null leaves printed abilities only.
    /// </summary>
    internal Majik.Core.Effects.ContinuousEffectsService? Layers { get; set; }

    /// <summary>
    /// Priority prompt. <see cref="PromptDto.ExpectedKinds"/> stays the coarse
    /// <see cref="PriorityKinds"/> list; the payload additionally carries the
    /// specific legal lands / casts / abilities
    /// (<see cref="PromptDto.LegalActions"/>, CR 117 / 305 / 601 / 602 / 605 / 606).
    /// </summary>
    public Task<PriorityAction> ChoosePriorityActionAsync(GameContext ctx, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        if (_pending != null)
        {
            throw new InvalidOperationException("A prompt is already pending.");
        }
        _pendingPayload = new PromptPayload(LegalActions: BuildLegalActions(ctx));
        _pendingPriorityContext = ctx;
        // CR 117.1 — every listed action can be submitted, also when the
        // coarse kinds miss it (a cast from the graveyard, a land from exile).
        var kinds = PriorityKinds.Build(ctx)
            .Union(KindsListed(_pendingPayload.LegalActions)).ToArray();
        try
        {
            return Prompt<PriorityAction>(ct, kinds);
        }
        catch
        {
            _pendingPayload = null;
            _pendingCastOptions = null;
            _pendingPriorityContext = null;
            throw;
        }
    }

    /// <summary>A fault building the legal actions (beyond the per-card
    /// containment inside <see cref="PriorityLegalActions.Build"/>) ships the
    /// prompt without the list instead of faulting the game; with no list only
    /// passing is accepted (#4940).</summary>
    private LegalActionsDto? BuildLegalActions(GameContext ctx)
    {
        _pendingCastOptions = null;
        try
        {
            var (dto, options) = PriorityLegalActions.BuildWithOptions(ctx, Layers);
            _pendingCastOptions = options;
            return dto;
        }
        catch (Exception ex)
        {
            GameFacade.ReportContainedFaultOnce(this, "PriorityLegalActions.Build", ex,
                $"PriorityLegalActions.Build for {_player.Name} threw; priority prompt sent without LegalActions");
            return null;
        }
    }

    public Task<MulliganDecision> ChooseMulliganAsync(GameContext ctx, IReadOnlyList<ICard> hand, int mulligansTaken, CancellationToken ct = default)
        => Prompt<MulliganDecision>(ct, typeof(MulliganCommand));

    /// <summary>
    /// CR 103.4 — after a London mulligan the player puts
    /// <paramref name="countToBottom"/> cards (= mulligans taken) on the
    /// bottom of their library. The base <see cref="IPlayerAgent"/> default
    /// auto-bottoms the first N, which silently picked for remote (human)
    /// players. This override stashes the required count on the prompt
    /// payload (so the portal can render the "bottom N card(s)" label and
    /// gate to exactly N) and awaits a <see cref="ChooseCardsToBottomCommand"/>
    /// back from the client. The command's <c>CardInstanceIds</c> are
    /// validated against the count + the player's hand in
    /// <see cref="Resolve"/> before the cards are bottomed.
    /// </summary>
    public Task<IReadOnlyList<ICard>> ChooseCardsToBottomAsync(GameContext ctx, IReadOnlyList<ICard> hand, int countToBottom, CancellationToken ct = default)
    {
        // Mirror ChooseLibraryPickAsync / ChooseSurveilDecisionAsync: stash
        // before Prompt fires PromptRequested observers, guard by checking
        // _pending so we don't smear stash on top of a still-pending prompt.
        if (_pending != null)
        {
            throw new InvalidOperationException("A prompt is already pending.");
        }
        _pendingBottomCount = countToBottom;
        _pendingPayload = new PromptPayload(
            Candidates: null,
            Label: countToBottom == 1 ? "bottom 1 card" : $"bottom {countToBottom} cards",
            BottomCount: countToBottom);
        try
        {
            // A closed seat (CR 104.3a) puts its first cards on the bottom.
            return Prompt<IReadOnlyList<ICard>>(() => hand.Take(countToBottom).ToList(), ct, typeof(ChooseCardsToBottomCommand));
        }
        catch
        {
            _pendingBottomCount = null;
            _pendingPayload = null;
            throw;
        }
    }

    /// <summary>
    /// CR 115 / 601.2c / 603.3 — target prompt. The <paramref name="request"/>
    /// arrives from the shared targeting pipeline
    /// (<c>TargetCollection.CollectAsync</c>) with its
    /// <see cref="TargetRequest.CandidateGatherer"/> already resolved into
    /// <see cref="TargetRequest.LegalCandidates"/> (the "you control" / type
    /// restriction). We stash that legal pool (CR 608.2b recheck in
    /// <see cref="Resolve"/>) and ship the card candidates onto the prompt
    /// payload so the portal renders ONLY legal targets — fixing the
    /// long-standing bug where the remote target prompt shipped no candidate
    /// list and accepted any instance id the client sent (illegal targets like
    /// an opponent's land / any creature were selectable for "target land you
    /// control"). When the request carries no machine-readable candidate pool
    /// (only a Description string), the stash is empty and the recheck falls
    /// back to resolving picks as-is — we don't over-filter requests whose
    /// legality we can't express.
    /// </summary>
    /// <summary>
    /// CR 115 — remote (human) players DO want the engine to synthesize a
    /// complete legal candidate pool when a card ships none: the portal can only
    /// render targets it is handed, so without this the human could never click a
    /// legal target (incl. a player) for an "any target"-style spell. Bots leave
    /// this false (their TargetPolicy heuristic works off the empty pool).
    /// </summary>
    public bool WantsSynthesizedTargetCandidates => true;

    /// <inheritdoc />
    /// <remarks>A person reads the reversal notice and chooses again.</remarks>
    public bool RepromptsAfterReversal => true;

    public Task<IReadOnlyList<object>> ChooseTargetsAsync(GameContext ctx, TargetRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_pending != null)
        {
            throw new InvalidOperationException("A prompt is already pending.");
        }

        // The pipeline resolves the CandidateGatherer before calling us, but
        // re-resolve defensively (ctx may differ) and union — ResolveCandidates
        // returns LegalCandidates unchanged when there's no gatherer.
        var candidates = request.ResolveCandidates(ctx);
        _pendingTargetCandidates = candidates;
        _pendingTargetMax = request.MaxTargets;

        // #4349 — CR 115.1b / 601.2c / 602.2b: how many targets this
        // requirement takes, and which requirement it is. Always shipped, so a
        // client never has to guess the count ("up to one" = 0..1).
        var targetsView = new TargetsViewDto(
            MinTargets: request.MinTargets,
            MaxTargets: request.MaxTargets,
            RequirementIndex: request.RequirementIndex,
            RequirementCount: request.RequirementCount);
        _pendingPayload = new PromptPayload(TargetsView: targetsView);

        // Only ship a candidate payload when the request actually carries a
        // machine-readable pool (gatherer or static LegalCandidates). An empty
        // pool → no candidate lists, so the portal's existing "no candidates →
        // free selection" behaviour is preserved for unrestricted requests and
        // the Resolve recheck no-ops for them.
        if (candidates.Count > 0)
        {
            var cardSnapshots = candidates
                .OfType<ICard>()
                // CR 708.2 — an opponent's face-down permanent stays masked.
                .Select(c => StateSnapshotter.SnapshotCard(c, _player))
                .ToList();
            // CR 115 — ship players in the pool too (previously dropped by the
            // card-only snapshot), so the portal can render a player HUD as a
            // clickable target. _pendingTargetCandidates (above) keeps the FULL
            // pool incl. players, so inbound validation still matches Player.Id.
            var playerSnapshots = candidates
                .OfType<Player>()
                .Select(p => new Majik.Core.Api.Dtos.PlayerCandidateDto(p.Id, p.Name, p.LifeTotal))
                .ToList();
            // CR 115 — ship stack spells in the pool too (counterspell "target
            // spell"; previously dropped by the card+player-only snapshot), so the
            // portal can make the rendered stack chip clickable as a target.
            // ISpell.Controller is non-null (Spell ctor rejects a null controller),
            // so Controller.Id is safe here. _pendingTargetCandidates (above) keeps
            // the FULL pool incl. spells, so inbound validation still matches
            // ISpell.Id (CandidateMatchesId).
            // CR 115.1 / 113.3 — abilities on the stack are targets too
            // ("counter target triggered ability"): ship them with their kind.
            var stackSnapshots = candidates
                .OfType<Majik.Core.Stack.IStackObject>()
                .Select(obj => StateSnapshotter.SnapshotStackObjectCore(obj, _player))
                .Select(dto => new Majik.Core.Api.Dtos.StackCandidateDto(
                    dto.Id, dto.Description, dto.ControllerId ?? Guid.Empty, dto.Kind))
                .ToList();
            _pendingPayload = new PromptPayload(
                Candidates: cardSnapshots.Count > 0 ? cardSnapshots : null,
                Label: request.Description,
                PlayerCandidates: playerSnapshots.Count > 0 ? playerSnapshots : null,
                StackCandidates: stackSnapshots.Count > 0 ? stackSnapshots : null,
                TargetsView: targetsView);
        }

        try
        {
            return Prompt<IReadOnlyList<object>>(ct, WithCancel(CastInProgress(ctx), typeof(ChooseTargetsCommand)));
        }
        catch
        {
            _pendingTargetCandidates = null;
            _pendingTargetMax = null;
            _pendingPayload = null;
            throw;
        }
    }

    /// <summary>
    /// PLAN 01 (Slice C) — unified declarative choice sink. Resolves any lazy
    /// candidate gatherer against the live ctx, stashes the candidate pool +
    /// kind so <see cref="Resolve"/> can validate + map the
    /// <see cref="ChoiceCommand"/> picks, then awaits the command from the
    /// client. The legacy per-prompt overrides (Yes/No, library pick, reveal,
    /// …) remain for callers that haven't migrated to <c>ChooseAsync</c>.
    /// </summary>
    public Task<IReadOnlyList<object>> ChooseAsync(
        GameContext ctx, ChoiceRequest req, CancellationToken ct = default)
        => ChooseCoreAsync(ctx, req, ct, label: null, decorate: null, cancellable: req?.Cancellable == true);

    // The interface's "pick zero or one card" shims (ChooseFromHand /
    // ChooseFromBattlefield / ChooseFromPile) document null as a decline the
    // calling effect handles, but declare Min 1. Now that ChoiceCommand counts
    // are enforced, the human seat states that contract explicitly (Optional)
    // so an empty selection stays a legal decline. Same prompt and payload as
    // the baseline answers; bots keep their own implementations.
    public Task<ICard?> ChooseFromHandAsync(
        Player chooser, IReadOnlyList<ICard> candidates, BotIntent intent, CancellationToken ct = default)
        => PickOneOrNoneAsync("choose from hand", candidates, intent, ct);

    public Task<ICard?> ChooseFromBattlefieldAsync(
        Player chooser, IReadOnlyList<ICard> candidates, BotIntent intent, CancellationToken ct = default)
        => PickOneOrNoneAsync("choose from battlefield", candidates, intent, ct);

    public Task<ICard?> ChooseFromPileAsync(
        Player chooser, IReadOnlyList<ICard> candidates, string pileLabel, BotIntent intent, CancellationToken ct = default)
        => PickOneOrNoneAsync(pileLabel, candidates, intent, ct);

    // "You may": the same prompt, but the ChoiceView says the minimum is 0, which is what a client
    // reads to offer taking nothing.
    public async Task<ICard?> ChooseOptionalFromPileAsync(
        Player chooser, IReadOnlyList<ICard> candidates, string pileLabel, BotIntent intent, CancellationToken ct = default)
    {
        var req = new ChoiceRequest(
            ChoiceKind.PickOne, pileLabel, Min: 0, Max: 1,
            Candidates: candidates, Intent: intent, Optional: true);
        var chosen = await ChooseAsync(null!, req, ct).ConfigureAwait(false);
        return chosen.Count > 0 ? (ICard)chosen[0] : null;
    }

    private async Task<ICard?> PickOneOrNoneAsync(
        string description, IReadOnlyList<ICard> candidates, BotIntent intent, CancellationToken ct)
    {
        var req = new ChoiceRequest(
            ChoiceKind.PickOne, description, Min: 1, Max: 1,
            Candidates: candidates, Intent: intent, Optional: true);
        var chosen = await ChooseAsync(null!, req, ct).ConfigureAwait(false);
        return chosen.Count > 0 ? (ICard)chosen[0] : null;
    }

    private Task<IReadOnlyList<object>> ChooseCoreAsync(
        GameContext ctx,
        ChoiceRequest req,
        CancellationToken ct,
        Func<object, string?>? label,
        Func<PromptPayload, PromptPayload>? decorate,
        bool cancellable = false)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (_pending != null)
        {
            throw new InvalidOperationException("A prompt is already pending.");
        }
        var live = req.ResolveCandidates(ctx);
        _pendingChoiceCandidates = live;
        _pendingChoiceKind = req.Kind;
        _pendingChoiceBounds = (req.Optional ? 0 : req.Min, req.Max);
        _pendingChoiceTap = req.Tap;

        // Ship the candidate cards + the choice descriptor onto the wire
        // payload (mirrors ChooseTargetsAsync). Without these the portal had
        // nothing to render for a generic "pick one creature" prompt and the
        // game wedged holding priority awaiting a ChoiceCommand the UI never
        // collected (live-play bug: Yawgmoth's "Sacrifice another creature"
        // cost, Grist, Sungold Sentinel, …). Candidates are the ICard / Permanent
        // members of the resolved legal pool; non-card candidates (e.g. a
        // gift recipient Player, a mode sentinel) carry no snapshot and the
        // payload candidate list is left null for them — the existing
        // bespoke views (gift, etc.) cover those.
        var cardSnapshots = live
            .OfType<ICard>()
            // CR 708.2 — an opponent's face-down permanent stays masked.
            .Select(c => StateSnapshotter.SnapshotCard(c, _player))
            .ToList();
        // Every option — cards, players, stack spells and value sentinels (a
        // colour, a card name, a mode index) — gets an answerable id on
        // ChoiceOptions; players also ship as PlayerCandidates (the shape the
        // targets prompt already uses). Before this, a choice over players or
        // sentinels shipped nothing the client could send back.
        var playerSnapshots = live
            .OfType<Player>()
            .Select(p => new Majik.Core.Api.Dtos.PlayerCandidateDto(p.Id, p.Name, p.LifeTotal))
            .ToList();
        var options = live.Select((c, i) => DescribeChoiceOption(c, i, label)).ToList();
        var payload = new PromptPayload(
            Candidates: cardSnapshots.Count > 0 ? cardSnapshots : null,
            Label: req.Description,
            ChoiceView: new ChoiceViewDto(req.Kind.ToString(), req.Min, req.Max),
            PlayerCandidates: playerSnapshots.Count > 0 ? playerSnapshots : null,
            ChoiceOptions: options);
        _pendingPayload = decorate?.Invoke(payload) ?? payload;
        try
        {
            return Prompt<IReadOnlyList<object>>(ct, WithCancel(cancellable, typeof(ChoiceCommand)));
        }
        catch
        {
            _pendingChoiceCandidates = null;
            _pendingChoiceKind = null;
            _pendingChoiceBounds = null;
            _pendingChoiceTap = null;
            _pendingPayload = null;
            throw;
        }
    }

    /// <summary>
    /// CR 601.2b / 107.3 — choose X. Ships <see cref="PromptDto.MinX"/> = 0 (X
    /// can't be negative; a negative answer is rejected) and, when the engine
    /// can tell, the mana-affordable <see cref="PromptDto.MaxX"/> hint (see
    /// <see cref="AffordableMaxX"/>).
    /// </summary>
    public Task<int> ChooseXAsync(GameContext ctx, ICard source, CancellationToken ct = default)
    {
        if (_pending != null)
        {
            throw new InvalidOperationException("A prompt is already pending.");
        }
        _pendingPayload = new PromptPayload(MinX: 0, MaxX: AffordableMaxX(ctx, source));
        try
        {
            // Cancellable only while casting: the dispatcher announces a cast's
            // X with the card still in the zone it is cast from (hand,
            // graveyard, exile), or the card is already on the stack being
            // cast, or announcing an activation (ctx.ActivatingPlayer). A source on
            // the battlefield otherwise (an upkeep
            // payment) or on the stack resolving (Harnessed Lightning) is not.
            var casting = CastInProgress(ctx)  // a cast, or announcing an activation
                || source.Zone is not (Majik.Core.Zones.ZoneType.Battlefield or Majik.Core.Zones.ZoneType.Stack);
            return Prompt<int>(ct, WithCancel(casting, typeof(ChooseXCommand)));
        }
        catch
        {
            _pendingPayload = null;
            throw;
        }
    }

    /// <summary>
    /// Upper bound on X for a spell being cast with {X} in its mana cost
    /// (CR 601.2b / 601.2f): the largest X whose total cost (X for each {X}
    /// symbol, then every tax, reduction and minimum such as Trinisphere's)
    /// the floating mana plus one activation of every untapped mana source
    /// covers, by <see cref="Majik.Core.Costs.CostReduction.LargestAffordableX"/>,
    /// the rule the bots use. Null when the source has no {X} mana cost or is
    /// already on the battlefield (X chosen during resolution or for an
    /// activated ability: the engine knows no bound there). A hint only: it
    /// can under-count variable-output mana abilities, so it is never enforced.
    /// </summary>
    private int? AffordableMaxX(GameContext? ctx, ICard? source)
    {
        if (source is not Card card || !card.ManaCostValue.HasX || card.Zone == Majik.Core.Zones.ZoneType.Battlefield)
        {
            return null;
        }
        try
        {
            var available = PriorityLegalActions.PotentialMana(_player, Layers);
            return Majik.Core.Costs.CostReduction.LargestAffordableX(
                card, _player, ctx?.AllPlayers, total => total.CheapestTotal <= available, upTo: available) ?? 0;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// #4425 — CR 616.1: the player orders the replacement effects; the
    /// orders are offered as the options of a "choose one" prompt (each
    /// option names the order and its outcome), so no new prompt kind.
    /// </summary>
    public Task<int> ChooseReplacementOrderAsync(
        GameContext ctx,
        IReadOnlyList<string> orders,
        CancellationToken ct = default)
        // Never part of announcing a spell or ability (it comes up as an event
        // is about to happen: resolution, combat or paying a cost), so no
        // cancel.
        => ChooseModeAmongAsync(null!, orders, Array.Empty<string?>(), null, ct);

    /// <summary>
    /// CR 700.2 — "choose one" modal prompt. Ships every mode
    /// (<see cref="PromptDto.ModeOptions"/>, index = the value
    /// <see cref="ChooseModeCommand.ModeIndex"/> accepts) with
    /// MinModes = MaxModes = 1; an out-of-range index is rejected.
    /// </summary>
    public Task<int> ChooseModeAsync(
        GameContext ctx,
        IReadOnlyList<string> modes,
        IReadOnlyList<Majik.Core.Cards.BotIntent>? modeIntents = null,
        CancellationToken ct = default)
        => ChooseModeAmongAsync(ctx, modes, Array.Empty<string?>(), modeIntents, ct);

    /// <summary>
    /// CR 700.2 — "choose one" with each mode's availability: a mode the
    /// engine says can't be chosen ships <c>IsChoosable = false</c> with the
    /// reason, and an answer naming it is rejected with that reason (prompt left
    /// pending).
    /// </summary>
    public Task<int> ChooseModeAmongAsync(
        GameContext ctx,
        IReadOnlyList<string> modes,
        IReadOnlyList<string?> unavailableReasons,
        IReadOnlyList<Majik.Core.Cards.BotIntent>? modeIntents = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(modes);
        if (_pending != null)
        {
            throw new InvalidOperationException("A prompt is already pending.");
        }
        _pendingModeCount = modes.Count;
        _pendingModeUnavailable = Enforced(unavailableReasons, modes.Count, min: 1);
        _pendingPayload = new PromptPayload(
            ModeOptions: ModeRows(modes, unavailableReasons), MinModes: 1, MaxModes: 1);
        try
        {
            return Prompt<int>(ct, WithCancel(CastInProgress(ctx), typeof(ChooseModeCommand)));
        }
        catch
        {
            _pendingModeCount = null;
            _pendingModeUnavailable = null;
            _pendingPayload = null;
            throw;
        }
    }

    private static IReadOnlyList<ModeOptionDto> ModeRows(
        IReadOnlyList<string> modes, IReadOnlyList<string?>? unavailable) =>
        modes.Select((text, i) =>
        {
            var why = unavailable != null && i < unavailable.Count ? unavailable[i] : null;
            return new ModeOptionDto(i, text ?? "", why == null, why);
        }).ToList();

    // The reasons are enforced only while enough modes remain choosable to
    // answer at all. When too few do, the cast is illegal whatever is picked
    // and is rewound at target collection (CR 601.2c), as before.
    private static IReadOnlyList<string?>? Enforced(
        IReadOnlyList<string?>? unavailable, int modeCount, int min)
    {
        if (unavailable == null || unavailable.All(r => r == null)) return null;
        var choosable = Enumerable.Range(0, modeCount).Count(i => i >= unavailable.Count || unavailable[i] == null);
        return choosable >= Math.Max(1, min) ? unavailable : null;
    }

    private static void RejectUnavailableMode(int index, IReadOnlyList<string?>? unavailable)
    {
        if (unavailable != null && index >= 0 && index < unavailable.Count && unavailable[index] is { } why)
        {
            throw new InvalidOperationException($"Mode {index} can't be chosen (CR 700.2): {why}");
        }
    }

    /// <summary>
    /// CR 700.2d / 700.2e — "choose one or more" (or "choose two") modal prompt.
    /// Answered with a <see cref="ChoiceCommand"/> (kind PickN) whose ids come
    /// from <see cref="PromptDto.ChoiceOptions"/> (one per mode, labelled with
    /// the mode text); <see cref="PromptDto.ModeOptions"/> / MinModes / MaxModes
    /// describe the choice. The answer is never repaired: a ChoiceCommand that
    /// repeats a mode (CR 700.2d), picks fewer than the minimum or more than the
    /// maximum, or names an id not offered is rejected with a reason and the
    /// prompt stays pending, the same policy as every prompt (validated in
    /// <see cref="Resolve"/>'s ChoiceCommand arm).
    /// </summary>
    public Task<IReadOnlyList<int>> ChooseModesAsync(
        GameContext ctx,
        IReadOnlyList<string> modes,
        int minModes,
        int maxModes,
        IReadOnlyList<Majik.Core.Cards.BotIntent>? modeIntents = null,
        CancellationToken ct = default)
        => ChooseModesAmongAsync(ctx, modes, minModes, maxModes, Array.Empty<string?>(), modeIntents, ct);

    /// <summary>The multi-mode twin of <see cref="ChooseModeAmongAsync"/>: a
    /// mode that can't be chosen ships <c>IsChoosable = false</c> with its
    /// reason, and a ChoiceCommand picking it is rejected (prompt left pending).</summary>
    public async Task<IReadOnlyList<int>> ChooseModesAmongAsync(
        GameContext ctx,
        IReadOnlyList<string> modes,
        int minModes,
        int maxModes,
        IReadOnlyList<string?> unavailableReasons,
        IReadOnlyList<Majik.Core.Cards.BotIntent>? modeIntents = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(modes);
        var min = Math.Max(1, minModes);
        var max = Math.Min(maxModes, modes.Count);
        var req = new ChoiceRequest(
            ChoiceKind.PickN,
            "Choose modes",
            Min: min,
            Max: max,
            Candidates: Enumerable.Range(0, modes.Count).Cast<object>().ToList(),
            Intent: Majik.Core.Cards.BotIntent.None,
            Optional: false);
        // Set inside decorate: it runs only once ChooseCoreAsync has checked no
        // other prompt is pending, so a refused call never touches that prompt.
        var stashed = false;
        Task<IReadOnlyList<object>> prompt;
        try
        {
            prompt = ChooseCoreAsync(ctx, req, ct, cancellable: CastInProgress(ctx),
                label: o => o is int i && i >= 0 && i < modes.Count ? modes[i] : null,
                decorate: p =>
                {
                    _pendingModeUnavailable = Enforced(unavailableReasons, modes.Count, min);
                    stashed = true;
                    return p with { ModeOptions = ModeRows(modes, unavailableReasons), MinModes = min, MaxModes = max };
                });
        }
        catch
        {
            if (stashed) _pendingModeUnavailable = null;
            throw;
        }
        var chosen = await prompt.ConfigureAwait(false);

        // Every accepted answer was validated (distinct offered ids, count in
        // [min, max]). The one unvalidated result is the empty decline handed
        // to the engine after the game closed (a concession while the prompt
        // was open): give it the first modes so the cast can unwind.
        if (chosen.Count == 0 && IsClosed)
            return Enumerable.Range(0, Math.Min(min, modes.Count)).ToList();
        return chosen.Cast<int>().ToList();
    }

    public Task<IReadOnlyList<ITriggeredAbility>> OrderTriggersAsync(GameContext ctx, IReadOnlyList<ITriggeredAbility> mine, CancellationToken ct = default)
    {
        // CR 603.3b — stash the engine-provided list so the eventual
        // OrderTriggersCommand can translate its ids back into the matching
        // ability instances, and ship every trigger id + description on the
        // payload so the client can render and answer the prompt. Stashed
        // BEFORE Prompt fires PromptRequested (observers build the PromptDto
        // synchronously from the payload), never on top of a pending prompt.
        ArgumentNullException.ThrowIfNull(mine);
        if (_pending != null)
        {
            throw new InvalidOperationException("A prompt is already pending.");
        }
        _pendingTriggerOrder = mine;
        var entryIds = TriggerEntryIds(mine);
        _pendingPayload = new PromptPayload(TriggerOptions: mine.Select((t, i) => DescribeTrigger(t, entryIds[i])).ToList());
        try
        {
            // A closed seat (CR 104.3a) keeps the order listed.
            return Prompt<IReadOnlyList<ITriggeredAbility>>(() => mine, ct, typeof(OrderTriggersCommand));
        }
        catch
        {
            _pendingTriggerOrder = null;
            _pendingPayload = null;
            throw;
        }
    }

    // CR 603.3b — wire row for one trigger. Text = the trigger's effect text
    // (joined) when the ability carries any, else "<source> trigger" (the same
    // fallback StateSnapshotter uses for a trigger on the stack).
    private TriggerOptionDto DescribeTrigger(ITriggeredAbility trigger, Guid entryId)
    {
        var sourceCard = trigger.Source as ICard;
        var hidden = StateSnapshotter.IsFaceDownTo(sourceCard, _player);
        var sourceName = hidden ? StateSnapshotter.DisplayName(sourceCard, _player) : sourceCard?.Name ?? "";
        var text = hidden ? "triggered ability" : EventPayloadBuilder.TriggerText(trigger);
        return new TriggerOptionDto(entryId,
            sourceCard is null ? null : StateSnapshotter.IdFor(sourceCard, _player), sourceName, text);
    }

    /// <summary>
    /// CR 603.2 / 603.3b — one wire id per trigger INSTANCE in
    /// <paramref name="triggers"/>. The trigger manager queues the registered
    /// ability object on every firing, so an ability that triggered twice in
    /// one batch (Blade of the Bloodchief when two creatures die together)
    /// appears twice with the same <see cref="ITriggeredAbility.Id"/>. The first
    /// occurrence keeps the ability's id; the n-th repeat gets an id derived
    /// deterministically from it, so the prompt and the answering
    /// <see cref="OrderTriggersCommand"/> agree without extra state.
    /// </summary>
    private static IReadOnlyList<Guid> TriggerEntryIds(IReadOnlyList<ITriggeredAbility> triggers)
    {
        var seen = new Dictionary<ITriggeredAbility, int>(ReferenceEqualityComparer.Instance);
        var used = new HashSet<Guid>();
        var ids = new List<Guid>(triggers.Count);
        foreach (var trigger in triggers)
        {
            seen.TryGetValue(trigger, out var occurrence);
            seen[trigger] = occurrence + 1;
            var id = trigger.Id;
            // Same derivation the stack uses for a repeat push (Stack.GetEntryIds),
            // so the prompt's ids are the stack objects' ids.
            for (var salt = occurrence; !used.Add(id); salt++)
            {
                id = Majik.Core.Stack.StackEntryIds.Repeat(trigger.Id, salt);
            }
            ids.Add(id);
        }
        return ids;
    }

    /// <summary>CR 601.2g-h — the payment prompt: what it pays for, the
    /// engine's proposal and what a plan of the player's own can name, on
    /// <see cref="PromptDto.ManaPayment"/>.</summary>
    public Task<Majik.Core.Payments.PaymentAnswer> ChoosePaymentAsync(
        GameContext ctx, Majik.Core.Payments.PaymentRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_pending != null) throw new InvalidOperationException("A prompt is already pending.");
        _pendingPayment = request;
        var cost = request.Mana;
        // #3916 — built here, for the seat that shows the prompt; a bot never
        // builds it.
        var options = request.Options;
        _pendingPhyrexianPips = cost.PhyrexianPips;
        var phyrexian = cost.PhyrexianPips.Count == 0 ? null
            : cost.PhyrexianPips.Select(c => "{" + c switch
            {
                Majik.Core.ValueObjects.ManaColor.White => "W",
                Majik.Core.ValueObjects.ManaColor.Blue => "U",
                Majik.Core.ValueObjects.ManaColor.Black => "B",
                Majik.Core.ValueObjects.ManaColor.Red => "R",
                _ => "G",
            } + "/P}").ToList();

        // CR 106.6, 605.3a — what a plan can name: each kind of unit, floating
        // or made by an ability the player could activate, under a key.
        var abilities = request.Abilities;
        var floating = _player.ManaPool.Units;
        _pendingUnits = new Dictionary<string, Majik.Core.Mana.ManaUnit>();
        var keys = new Dictionary<Majik.Core.Mana.ManaUnit, string>();
        foreach (var unit in floating.Concat(abilities.SelectMany(a => a.Makes)))
        {
            if (keys.ContainsKey(unit)) continue;
            var key = "u" + keys.Count;
            keys[unit] = key;
            _pendingUnits[key] = unit;
        }
        var units = keys.Select(k => new ManaUnitDto(
            k.Value, Majik.Core.Payments.CostSymbol.Of(k.Key.Color).ToString(),
            k.Key.Source == default ? null : k.Key.Source.CardId,
            floating.Count(u => u.Equals(k.Key)), k.Key.Restriction?.Description, k.Key.Rider?.Description)).ToList();
        var abilityOptions = abilities.Select(a => new ManaAbilityOptionDto(
            StateSnapshotter.IdFor(a.Source, _player), a.Use.Ability, a.Ability.ManaGenerated.ToBraceString(),
            a.Makes.Select(u => keys[u]).ToList(), a.Ability.CostSacrificesOrDiscards)).ToList();

        _pendingPayload = new PromptPayload(ManaPayment: new ManaPaymentViewDto(
            request.StackEntryId, request.Source is { } paying ? StateSnapshotter.IdFor(paying, _player) : Guid.Empty,
            request.Source is { } source ? StateSnapshotter.DisplayName(source, _player) : request.Cost.What,
            cost.ToBraceString(), cost.RemainingAfter(_player.ManaPool.Counts), request.AutoPayAvailable && options.AutoPayUnavailable is null,
            options.Sources.Select(o => new ManaSourceOptionDto(
                StateSnapshotter.IdFor(o.Source, _player), StateSnapshotter.DisplayName(o.Source, _player),
                o.Produces, o.SpendsPermanent, o.CostNote)).ToList(),
            options.AutoPayUnavailable is { } why ? ToDto(why) : null,
            phyrexian, phyrexian is null ? null : _player.LifeTotal,
            options.AutoPayCosts,
            request.Proposal is { } proposal ? ToDto(proposal, keys) : null,
            units, abilityOptions));
        try
        {
            // CR 601.2 / CR 727 — CancelCastCommand is offered alongside
            // ChooseManaCommand at the cost-payment prompt so the remote
            // (human) player can back out before any mana is spent.
            return Prompt<Majik.Core.Payments.PaymentAnswer>(ct, typeof(ChooseManaCommand), typeof(CancelCastCommand));
        }
        catch
        {
            _pendingPayload = null;
            throw;
        }
    }

    /// <summary>A plan as the wire carries it: each unit by its key on this
    /// prompt, each Phyrexian pip paid with life by its index.</summary>
    private PaymentPlanDto ToDto(Majik.Core.Payments.PaymentPlan plan, Dictionary<Majik.Core.Mana.ManaUnit, string> keys)
    {
        var pips = _pendingPhyrexianPips.ToList();
        var life = new List<int>();
        foreach (var color in plan.LifePips)
        {
            var index = Enumerable.Range(0, pips.Count).FirstOrDefault(i => pips[i] == color && !life.Contains(i), -1);
            if (index >= 0) life.Add(index);
        }
        return new PaymentPlanDto(
            plan.Activations.Select(a => new ManaAbilityUseDto(a.Source.CardId, a.Ability)).ToList(),
            plan.Assignments.Where(a => keys.ContainsKey(a.Unit))
                .Select(a => new UnitAssignmentDto(keys[a.Unit], a.Pays.ToString())).ToList(),
            life.Count == 0 ? null : life);
    }

    /// <summary>The plan <paramref name="dto"/> names, for the open prompt.
    /// A plan that names no units leaves them to the engine.</summary>
    private Majik.Core.Payments.PaymentPlan ToPlan(PaymentPlanDto dto, Majik.Core.Payments.PaymentRequest request)
    {
        var activations = (dto.Activations ?? Array.Empty<ManaAbilityUseDto>())
            .Select(a => Majik.Core.Payments.ManaAbilityUse.Of(ResolveCard(a.PermanentId), a.Ability)).ToList();
        var life = PhyrexianLifeColors(dto.PhyrexianLifePips) ?? Array.Empty<Majik.Core.ValueObjects.ManaColor>();
        if (dto.Assignments is null) return request.PlanWith(activations, life);
        var assignments = dto.Assignments.Select(a =>
        {
            if (!_pendingUnits.TryGetValue(a.Unit, out var unit))
                throw new InvalidOperationException($"This prompt lists no unit of mana '{a.Unit}'.");
            if (!Majik.Core.Payments.CostSymbol.TryParse(a.Pays, out var pays))
                throw new InvalidOperationException($"'{a.Pays}' is not a symbol a unit of mana pays; use {{W}}, {{U}}, {{B}}, {{R}}, {{G}}, {{C}} or {{1}}.");
            return new Majik.Core.Payments.UnitAssignment(unit, pays);
        });
        return new Majik.Core.Payments.PaymentPlan(
            [.. activations], [.. assignments],
            [.. life.Select(c => (Majik.Core.Payments.NonManaChoice)new Majik.Core.Payments.PhyrexianLife(c))]);
    }

    /// <summary>CR 107.4f — the colours of the open prompt's Phyrexian pips that
    /// <paramref name="indexes"/> names; null when it names none (the payment
    /// chooses). An index out of range, or named twice, is refused.</summary>
    private IReadOnlyList<Majik.Core.ValueObjects.ManaColor>? PhyrexianLifeColors(IReadOnlyList<int>? indexes)
    {
        if (indexes is null) return null;
        if (indexes.Distinct().Count() != indexes.Count)
            throw new InvalidOperationException("A Phyrexian pip can be paid with life only once (CR 107.4f).");
        if (indexes.Any(i => i < 0 || i >= _pendingPhyrexianPips.Count))
            throw new InvalidOperationException(
                $"This cost has {_pendingPhyrexianPips.Count} Phyrexian pip(s); PhyrexianLifePips names one it does not have (CR 107.4f).");
        return indexes.Select(i => _pendingPhyrexianPips[i]).ToList();
    }

    private ManaPaymentProblemDto ToDto(Majik.Core.Costs.ManaPaymentProblem problem) =>
        new(problem.Kind.ToString(), problem.Sources.Select(s => StateSnapshotter.IdFor(s, _player)).ToList(), problem.Text);

    // The id this player knows a permanent by (CR 708.2).
    private Guid Known(Permanent permanent) => StateSnapshotter.IdFor(permanent, _player);

    /// <summary>
    /// CR 508.1a — declare-attackers prompt. Ships the engine-computed
    /// <paramref name="eligibleAttackers"/> on the payload
    /// (<see cref="PromptDto.EligibleAttackerIds"/>) so the client can offer
    /// exactly the creatures that may attack.
    /// </summary>
    public Task<CombatPlan> DeclareAttackersAsync(GameContext ctx, IReadOnlyList<Permanent> eligibleAttackers, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(eligibleAttackers);
        // Mirror the other payload-bearing prompts: stash before Prompt fires
        // PromptRequested observers, never on top of a still-pending prompt.
        if (_pending != null)
        {
            throw new InvalidOperationException("A prompt is already pending.");
        }
        var players = ctx?.AllPlayers is { Count: > 0 } all ? all : new[] { _player };
        var defender = players.FirstOrDefault(p => !ReferenceEquals(p, _player));
        var restrictions = Majik.Core.Combat.AttackRestrictionRegistryProvider.Current;
        var defenderIds = Majik.Core.Combat.CombatDeclarationRules.LegalDefenders(_player, players)
            .Select(d => d is Player pl ? pl.Id : StateSnapshotter.IdFor((ICard)d, _player))
            .ToList();
        var mustAttack = Majik.Core.Combat.CombatDeclarationRules.MustAttack(eligibleAttackers, _player, players, Layers, restrictions);
        _pendingPayload = new PromptPayload(
            EligibleAttackerIds: eligibleAttackers.Select(Known).ToList(),
            AttackOptions: eligibleAttackers.Select(p => new AttackOptionDto(
                Known(p),
                defenderIds,
                mustAttack.Contains(p),
                Majik.Core.Combat.CombatDeclarationRules.HasMarker(p, Majik.Core.Combat.CombatDeclarationRules.CantAttackAloneKeyword))).ToList(),
            RequirementsToObey: Majik.Core.Combat.CombatDeclarationRules.MaxAttackRequirements(
                eligibleAttackers, _player, players, Layers, restrictions));
        _pendingCombat = new CombatPromptState(eligibleAttackers, Array.Empty<Permanent>(), players, defender, restrictions);
        try
        {
            return Prompt<CombatPlan>(ct, typeof(DeclareAttackersCommand));
        }
        catch
        {
            _pendingPayload = null;
            _pendingCombat = null;
            throw;
        }
    }

    /// <summary>
    /// CR 509.1a — declare-blockers prompt. Ships the engine-supplied
    /// <paramref name="attackers"/> and <paramref name="eligibleBlockers"/> on the
    /// payload (<see cref="PromptDto.AttackerIds"/> /
    /// <see cref="PromptDto.EligibleBlockerIds"/>).
    /// </summary>
    public Task<BlockPlan> DeclareBlockersAsync(GameContext ctx, IReadOnlyList<Permanent> attackers, IReadOnlyList<Permanent> eligibleBlockers, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(attackers);
        ArgumentNullException.ThrowIfNull(eligibleBlockers);
        if (_pending != null)
        {
            throw new InvalidOperationException("A prompt is already pending.");
        }
        var legal = Majik.Core.Combat.CombatDeclarationRules.LegalBlocks(attackers, eligibleBlockers, Layers);
        _pendingPayload = new PromptPayload(
            AttackerIds: attackers.Select(Known).ToList(),
            EligibleBlockerIds: eligibleBlockers.Select(Known).ToList(),
            BlockOptions: eligibleBlockers.Where(legal.ContainsKey).Select(b => new BlockOptionDto(
                Known(b),
                legal[b].Select(Known).ToList(),
                Majik.Core.Combat.CombatDeclarationRules.HasMarker(b, Majik.Core.Combat.CombatDeclarationRules.CantBlockAloneKeyword))).ToList(),
            AttackerBlockRules: attackers.Select(a => new AttackerBlockRuleDto(
                Known(a),
                Majik.Core.Combat.CombatDeclarationRules.MinBlockers(a),
                Majik.Core.Combat.CombatAbilities.MustBeBlockedByAllAble(a))).ToList(),
            RequirementsToObey: Majik.Core.Combat.CombatDeclarationRules.MaxBlockRequirements(attackers, eligibleBlockers, Layers));
        _pendingCombat = new CombatPromptState(
            eligibleBlockers, attackers, ctx?.AllPlayers ?? Array.Empty<Player>(), _player, null);
        try
        {
            return Prompt<BlockPlan>(ct, typeof(DeclareBlockersCommand));
        }
        catch
        {
            _pendingPayload = null;
            _pendingCombat = null;
            throw;
        }
    }

    // CR 508.1 — translate the wire DeclareAttackersCommand into the
    // engine-shaped CombatPlan. Each declaration carries an attacker (must
    // be a Creature this agent controls) and a defender (either a Player
    // id or a Planeswalker InstanceId on the battlefield). We resolve the
    // attacker via _cardLookup and the defender by trying _playerLookup
    // first, then falling back to _cardLookup expecting a Planeswalker.
    // Empty Attackers list = "attack with nothing", which is a legal plan
    // and falls out naturally (CR 508.2 — declaring no attackers is fine).
    private CombatPlan BuildCombatPlan(DeclareAttackersCommand cmd)
    {
        if (cmd.Attackers.Count == 0)
        {
            return Checked(CombatPlan.None);
        }

        // CR 508.1a — validate against what the engine offered (TurnDriver's
        // layer-aware eligibility, CR 613.1c), not the C# class: an animated
        // land or a creature-typed Land instance is an eligible attacker
        // without being a Creature object. Without an offered list, fall back
        // to "effectively a creature".
        var eligible = _pendingPayload?.EligibleAttackerIds;
        var decls = new List<AttackerDeclaration>(cmd.Attackers.Count);
        foreach (var dto in cmd.Attackers)
        {
            var card = ResolveCard(dto.AttackerInstanceId);
            if (eligible != null ? !eligible.Contains(dto.AttackerInstanceId) : !IsEffectivelyCreature(card))
            {
                throw new InvalidOperationException(
                    $"Attacker {dto.AttackerInstanceId} is not an eligible attacker (CR 508.1a).");
            }

            var defender = ResolveDefender(dto.DefenderId);
            decls.Add(new AttackerDeclaration((Permanent)card, defender));
        }
        return Checked(new CombatPlan(decls));
    }

    /// <summary>CR 508.1 — an illegal attack (a restriction broken or a
    /// must-attack creature left home) is rejected with the reason; the
    /// prompt stays open.</summary>
    private CombatPlan Checked(CombatPlan plan)
    {
        if (_pendingCombat is { Defender: { } defender } s
            && Majik.Core.Combat.CombatDeclarationRules.ValidateAttacks(
                plan, s.Eligible, _player, defender, s.Players, Layers, s.Restrictions) is { } reason)
        {
            throw new InvalidOperationException($"Illegal attack: {reason}");
        }
        return plan;
    }

    /// <summary>CR 509.1 — an illegal block (a restriction broken or a
    /// requirement unmet) is rejected with the reason; the prompt stays
    /// open.</summary>
    private BlockPlan Checked(BlockPlan plan)
    {
        if (_pendingCombat is { } s
            && Majik.Core.Combat.CombatDeclarationRules.ValidateBlocks(plan, s.Attackers, s.Eligible, Layers) is { } reason)
        {
            throw new InvalidOperationException($"Illegal block: {reason}");
        }
        return plan;
    }

    private static bool IsEffectivelyCreature(ICard card) => card is Permanent p && p.IsEffectivelyCreature();

    // CR 509.1 — translate the wire DeclareBlockersCommand. Each blocker
    // must be a Creature this agent controls; each attacker (referenced
    // by InstanceId) must be a Creature on the battlefield. Multiple
    // blockers may target the same attacker — declaration order in the
    // wire list determines damage-assignment order downstream
    // (CR 509.2 — the defending player orders blockers when declaring).
    private BlockPlan BuildBlockPlan(DeclareBlockersCommand cmd)
    {
        if (cmd.Blockers.Count == 0)
        {
            return Checked(BlockPlan.None);
        }

        // CR 509.1a — same agreement as attackers: a blocker must be one the
        // engine offered, and the creature it blocks one of the attackers the
        // engine listed (both layer-aware, CR 613.1c); without offered lists,
        // fall back to "effectively a creature".
        var eligibleBlockers = _pendingPayload?.EligibleBlockerIds;
        var attackers = _pendingPayload?.AttackerIds;
        var decls = new List<BlockerDeclaration>(cmd.Blockers.Count);
        foreach (var dto in cmd.Blockers)
        {
            var blockerCard = ResolveCard(dto.BlockerInstanceId);
            if (eligibleBlockers != null ? !eligibleBlockers.Contains(dto.BlockerInstanceId) : !IsEffectivelyCreature(blockerCard))
            {
                throw new InvalidOperationException(
                    $"Blocker {dto.BlockerInstanceId} is not an eligible blocker (CR 509.1a).");
            }

            var attackerCard = ResolveCard(dto.AttackerInstanceId);
            if (attackers != null ? !attackers.Contains(dto.AttackerInstanceId) : !IsEffectivelyCreature(attackerCard))
            {
                throw new InvalidOperationException(
                    $"Attacker {dto.AttackerInstanceId} is not an attacking creature (CR 509.1a).");
            }

            decls.Add(new BlockerDeclaration((Permanent)blockerCard, (Permanent)attackerCard));
        }
        return Checked(new BlockPlan(decls));
    }

    private object ResolveDefender(Guid defenderId)
    {
        var player = _playerLookup?.Invoke(defenderId);
        if (player != null) return player;

        // Fall back to planeswalker on the battlefield.
        var card = _cardLookup?.Invoke(defenderId);
        if (card is Majik.Core.Cards.Permanent pw && pw.IsEffectivePlaneswalker()) return pw;

        throw new InvalidOperationException(
            $"Defender {defenderId} is neither a known player nor a Planeswalker.");
    }

    /// <summary>
    /// CR 701.20 — scry prompt. The <see cref="IPlayerAgent"/> default
    /// all-to-bottom posture is wrong for a HUMAN seat, and the previous
    /// RemoteAgent override THREW <see cref="NotImplementedException"/> — so
    /// ANY scry resolving for the human seat (the prod binder-chain scry
    /// effect <c>await</c>s this during stack resolution) threw out of the
    /// resolution, faulting the priority loop (a no-progress wedge: fail-fast
    /// crash in DEBUG, swallowed in Release leaving the loop awaiting a task
    /// that never completes). Surveil was wired but scry was not — this closes
    /// that gap, exactly mirroring <see cref="ChooseSurveilDecisionAsync"/>:
    /// snapshot the engine-peeked top-N onto the prompt payload so the portal
    /// can render the scry modal, then await a <see cref="ChooseScryCommand"/>
    /// back from the client. The command's <c>ToBottomInstanceIds</c> /
    /// <c>TopOrderInstanceIds</c> are validated against the peeked set in
    /// <see cref="Resolve"/> before constructing the
    /// <see cref="ScryAction.ScryDecision"/>.
    /// </summary>
    public Task<ScryAction.ScryDecision> ChooseScryDecisionAsync(
        GameContext? ctx,
        IReadOnlyList<ICard> peeked,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(peeked);
        // Mirror ChooseSurveilDecisionAsync: stash before Prompt fires
        // PromptRequested observers, guard by checking _pending so we don't
        // smear stash on top of a still-pending prompt.
        if (_pending != null)
        {
            throw new InvalidOperationException("A prompt is already pending.");
        }
        var snapshots = peeked.Select(StateSnapshotter.SnapshotCard).ToList();
        _pendingScryPeeked = peeked;
        _pendingPayload = new PromptPayload(
            Label: peeked.Count == 1 ? "scry 1" : $"scry {peeked.Count}",
            ScryView: snapshots);
        try
        {
            // A closed seat (CR 104.3a) leaves the cards on top as they are.
            return Prompt<ScryAction.ScryDecision>(
                () => new ScryAction.ScryDecision(Array.Empty<ICard>(), peeked), ct, typeof(ChooseScryCommand));
        }
        catch
        {
            _pendingScryPeeked = null;
            _pendingPayload = null;
            throw;
        }
    }

    /// <summary>
    /// CR 701.42 — surveil prompt. Default in <see cref="IPlayerAgent"/>
    /// auto-keeps all peeked cards on top, which caused remote (human)
    /// players to see DSK surveil lands ETB and silently send nothing to
    /// the graveyard (pre-fix RemoteAgent threw NotImplementedException —
    /// the engine then crashed the resolve closure under the
    /// GetAwaiter().GetResult() bridge). Override snapshots the engine-
    /// peeked top-N onto the prompt payload so the portal can render the
    /// surveil modal, then awaits a <see cref="ChooseSurveilCommand"/> back
    /// from the client. The command's <c>ToGraveyardInstanceIds</c> /
    /// <c>TopOrderInstanceIds</c> are validated against the peeked set in
    /// <see cref="Resolve"/> before constructing the
    /// <see cref="SurveilAction.SurveilDecision"/>.
    /// </summary>
    public Task<SurveilAction.SurveilDecision> ChooseSurveilDecisionAsync(
        GameContext? ctx,
        IReadOnlyList<ICard> peeked,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(peeked);
        // Mirror ChooseLibraryPickAsync: stash before Prompt fires
        // PromptRequested observers, guard by checking _pending so we don't
        // smear stash on top of a still-pending prompt.
        if (_pending != null)
        {
            throw new InvalidOperationException("A prompt is already pending.");
        }
        var snapshots = peeked.Select(StateSnapshotter.SnapshotCard).ToList();
        _pendingSurveilPeeked = peeked;
        _pendingPayload = new PromptPayload(
            Candidates: null,
            Label: peeked.Count == 1 ? "surveil 1" : $"surveil {peeked.Count}",
            LibraryView: null,
            SurveilView: snapshots);
        try
        {
            // A closed seat (CR 104.3a) leaves the cards on top as they are.
            return Prompt<SurveilAction.SurveilDecision>(
                () => new SurveilAction.SurveilDecision(Array.Empty<ICard>(), peeked), ct, typeof(ChooseSurveilCommand));
        }
        catch
        {
            _pendingSurveilPeeked = null;
            _pendingPayload = null;
            throw;
        }
    }

    /// <summary>
    /// CR 701.19a — library search. Default in <see cref="IPlayerAgent"/>
    /// auto-picks <c>candidates[0]</c>, which caused remote (human) users
    /// to see Green Sun's Zenith / Mystical Tutor / Path to Exile etc.
    /// resolve silently without any UI. Override snapshots the engine-
    /// filtered candidates onto the prompt payload so the portal can
    /// render a searchable list, then awaits a
    /// <see cref="ChooseLibraryPickCommand"/> back from the client. The
    /// command's <c>SelectedInstanceId</c> is resolved against the
    /// candidate set in <see cref="Resolve"/>; a <see langword="null"/>
    /// id models the legal "find nothing" branch.
    /// </summary>
    public Task<ICard?> ChooseLibraryPickAsync(
        GameContext? ctx,
        IReadOnlyList<ICard> candidates,
        string kindLabel,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        // Stash candidates + payload BEFORE Prompt invokes PromptRequested
        // observers — GameFacade.BuildPrompt reads PendingPayload
        // synchronously from inside the observer to populate the wire
        // PromptDto's Candidates/Label fields. If Prompt threw because a
        // prompt is already outstanding (_pending != null), we'd be
        // smearing our stash on top of the prior prompt's state — guard
        // by checking _pending first, mirroring the same gate Prompt uses.
        if (_pending != null)
        {
            throw new InvalidOperationException("A prompt is already pending.");
        }
        var snapshots = candidates.Select(StateSnapshotter.SnapshotCard).ToList();
        // CR 701.19a — while a player is searching their library, that player
        // may look at it. Snapshot the full library (top-to-bottom order) so
        // the portal can render a deck-flip view with candidates highlighted
        // and ineligible cards muted. The prompt is published only to the
        // searching player (per-recipient SignalR routing), so the opponent
        // never sees the library order.
        var libraryView = _player.Zones.Library.GetCards()
            .Select(StateSnapshotter.SnapshotCard)
            .ToList();
        _pendingLibraryCandidates = candidates;
        _pendingPayload = new PromptPayload(
            Candidates: snapshots,
            Label: kindLabel,
            LibraryView: libraryView);
        try
        {
            // A closed seat (CR 104.3a) finds nothing (CR 701.23b).
            return Prompt<ICard?>(() => null, ct, typeof(ChooseLibraryPickCommand));
        }
        catch
        {
            _pendingLibraryCandidates = null;
            _pendingPayload = null;
            throw;
        }
    }

    /// <summary>
    /// CR 701.15 — reveal-and-choose prompt (Malevolent Rumble, Impulse,
    /// Sleight of Hand, See the Unwritten, …). Default in
    /// <see cref="IPlayerAgent"/> auto-picks the first eligible card,
    /// which causes remote (human) users to see the spell resolve
    /// silently. Override snapshots every revealed card (full set —
    /// so the portal can render the reveal pile) plus the eligible
    /// subset's instance IDs onto the prompt payload, then awaits a
    /// <see cref="ChooseFromRevealedCommand"/> back from the client.
    /// The command's <c>InstanceId</c> is resolved against the eligible
    /// set in <see cref="Resolve"/>; a <see langword="null"/> id models
    /// the legal "decline" branch (only legal when
    /// <paramref name="optional"/> = true OR <paramref name="eligible"/>
    /// is empty).
    /// <para>
    /// Empty eligible still fires the prompt so the player sees the
    /// reveal — matches the "search prompt on empty candidates" UX
    /// principle from <see cref="ChooseLibraryPickAsync"/> (the silent-
    /// no-op bug we already fixed for tutors).
    /// </para>
    /// </summary>
    public Task<ICard?> ChooseFromRevealedAsync(
        GameContext? ctx,
        IReadOnlyList<ICard> revealed,
        IReadOnlyList<ICard> eligible,
        bool optional,
        string label,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(revealed);
        ArgumentNullException.ThrowIfNull(eligible);
        ArgumentNullException.ThrowIfNull(label);
        // Mirror ChooseLibraryPickAsync / ChooseSurveilDecisionAsync: stash
        // before Prompt fires PromptRequested observers, guard by checking
        // _pending so we don't smear stash on top of a still-pending prompt.
        if (_pending != null)
        {
            throw new InvalidOperationException("A prompt is already pending.");
        }
        var revealedSnapshots = revealed.Select(StateSnapshotter.SnapshotCard).ToList();
        var eligibleIds = new HashSet<Guid>(eligible.Select(c => c.InstanceId));
        _pendingRevealedEligible = eligible;
        _pendingRevealedOptional = optional;
        _pendingPayload = new PromptPayload(
            Candidates: null,
            Label: label,
            LibraryView: null,
            SurveilView: null,
            YesNoView: null,
            RevealView: new RevealView(
                Revealed: revealedSnapshots,
                EligibleInstanceIds: eligibleIds,
                Optional: optional,
                Label: label));
        try
        {
            // A closed seat (CR 104.3a) takes none, or the first it must take.
            return Prompt<ICard?>(() => optional ? null : eligible.FirstOrDefault(), ct, typeof(ChooseFromRevealedCommand));
        }
        catch
        {
            _pendingRevealedEligible = null;
            _pendingRevealedOptional = false;
            _pendingPayload = null;
            throw;
        }
    }

    /// <summary>
    /// CR 118.3, 605.3a — a cost asked while a spell or ability resolves
    /// (Mana Leak's tax, a Pact, echo): the person sees the same Yes/No prompt
    /// (<see cref="YesNoViewDto"/>, answered with <see cref="ChooseYesNoCommand"/>)
    /// as for an attack tax; on yes the engine follows with the mana prompt.
    /// </summary>
    public Task<bool> ChooseToPayAsync(GameContext? ctx, PaymentOffer offer, CancellationToken ct = default)
        => ChooseYesNoAsync(ctx, offer.Question, offer.SourceName, ct);

    /// <summary>
    /// #3983 — CR 201.3: the person may name any card. The prompt carries
    /// <see cref="CardNameViewDto"/> (the names they have seen, and whether a land's
    /// name is allowed); they search with <see cref="GameFacade.SearchCardNames"/>
    /// and answer with <see cref="ChooseCardNameCommand"/>.
    /// </summary>
    public Task<string> ChooseCardNameAsync(GameContext? ctx, CardNameRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_pending != null) throw new InvalidOperationException("A prompt is already pending.");
        _pendingPayload = new PromptPayload(
            Label: request.Label,
            CardNameView: new CardNameViewDto(request.Label, request.Suggested, request.NonlandOnly, request.SourceCardName));
        try
        {
            // A closed seat (CR 104.3a) names the first suggestion.
            return Prompt<string>(
                () => request.Suggested.Count > 0 ? request.Suggested[0] : string.Empty, ct, typeof(ChooseCardNameCommand));
        }
        catch
        {
            _pendingPayload = null;
            throw;
        }
    }

    /// <summary>Legacy overload: the engine asks through
    /// <see cref="ChooseCardNameAsync(GameContext?, CardNameRequest, CancellationToken)"/>.</summary>
    public Task<string> ChooseCardNameAsync(GameContext? ctx, IReadOnlyList<string> suggested, string constraintLabel,
        string fallback = "", CancellationToken ct = default)
        => ChooseCardNameAsync(ctx, new CardNameRequest($"Choose {constraintLabel}", suggested ?? Array.Empty<string>(),
            constraintLabel.Contains("nonland", StringComparison.OrdinalIgnoreCase), null), ct);


    /// <summary>
    /// CR 117.x / 605.1 — wire-shaped Yes/No prompt. Default in
    /// <see cref="IPlayerAgent"/> delegates to the legacy intent-driven
    /// overload which is fine for bot agents but auto-decides for remote
    /// (human) players, so this override stashes a
    /// <see cref="YesNoViewDto"/> on the prompt payload and awaits a
    /// <see cref="ChooseYesNoCommand"/> back from the client.
    /// </summary>
    /// <summary>
    /// CR 117.x / 605.1 / 603.5 — a person's own "you may" choice is theirs
    /// (#4134): the intent is a bot's classification and is ignored here; the
    /// person sees the question, named after the source card.
    /// </summary>
    public Task<bool> ChooseOptionalAsync(
        string question,
        BotIntent intent,
        string? sourceCardName,
        CancellationToken ct = default)
        => ChooseYesNoAsync(null, question, sourceCardName, ct);

    /// <summary>
    /// #4134 — the intent-only overload has no source card; the interface
    /// default would answer it by the bot heuristic, deciding the person's
    /// optional choice for them. A person is always asked.
    /// </summary>
    public Task<bool> ChooseYesNoAsync(
        string question,
        BotIntent intent,
        CancellationToken ct = default)
        => ChooseYesNoAsync(null, question, sourceCardName: null, ct);

    public Task<bool> ChooseYesNoAsync(
        GameContext? ctx,
        string question,
        string? sourceCardName,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(question))
            throw new ArgumentException("Question must be non-empty.", nameof(question));
        // Mirror ChooseLibraryPickAsync / ChooseSurveilDecisionAsync: stash
        // before Prompt fires PromptRequested observers, guard by checking
        // _pending so we don't smear stash on top of a still-pending prompt.
        if (_pending != null)
        {
            throw new InvalidOperationException("A prompt is already pending.");
        }
        _pendingPayload = new PromptPayload(
            Candidates: null,
            Label: null,
            LibraryView: null,
            SurveilView: null,
            YesNoView: new YesNoViewDto(
                Question: question,
                SourceCardName: sourceCardName));
        try
        {
            return Prompt<bool>(ct, typeof(ChooseYesNoCommand));
        }
        catch
        {
            _pendingPayload = null;
            throw;
        }
    }

    /// <summary>
    /// CR 601.2d / CR 119.4 — divide-damage allocation prompt (Inferno Titan,
    /// Fury, Avacyn's Judgment, Arc Lightning, …). The baseline answer
    /// even-splits the damage, which silently auto-allocated for remote (human)
    /// players — they never saw a "how do you want to divide this?" UI. This
    /// override stashes a <see cref="DamageDivisionViewDto"/> (source name,
    /// total, one labelled row per already-chosen target in engine slot order)
    /// onto the prompt payload and awaits a
    /// <see cref="ChooseDamageDivisionCommand"/> back from the client. The
    /// command's per-target amounts are mapped back to the engine's slot order
    /// by id in <see cref="Resolve"/>; the downstream
    /// <see cref="DamageDivisionDefaults.Normalize"/> (run by
    /// <see cref="Majik.Core.Game.SpellCastFlow"/> / the trigger dispatch seam)
    /// then guarantees a legal split (each ≥1, summing to the printed total),
    /// so a malformed wire payload can never deal the wrong amount.
    /// <para>
    /// Behaviour-preserving until the portal UI lands: a client that simply
    /// echoes an even split (or one that the engine normalises to even) deals
    /// exactly what the pre-prompt default did. The new contract surfaces the
    /// CHOICE; it doesn't change any default damage.
    /// </para>
    /// </summary>
    public Task<IReadOnlyList<int>> ChooseDamageDivisionAsync(
        GameContext? ctx,
        ICard source,
        int totalDamage,
        IReadOnlyList<object> targets,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(targets);
        // No targets → nothing to divide; mirror the baseline answer (empty
        // split) without firing a prompt the portal can't render.
        if (targets.Count == 0)
        {
            return Task.FromResult<IReadOnlyList<int>>(Array.Empty<int>());
        }
        // Mirror the other prompt overrides: stash before Prompt fires
        // PromptRequested observers, guard by checking _pending so we don't
        // smear stash on top of a still-pending prompt.
        if (_pending != null)
        {
            throw new InvalidOperationException("A prompt is already pending.");
        }
        var targetRows = targets
            .Select(t => new DamageDivisionTargetDto(
                DamageDivisionTargetId(t),
                DamageDivisionTargetName(t, _player)))
            .ToList();
        _pendingDamageDivisionTargets = targets;
        _pendingPayload = new PromptPayload(
            Candidates: null,
            Label: $"Divide {totalDamage} damage",
            DamageDivisionView: new DamageDivisionViewDto(
                SourceCardName: StateSnapshotter.DisplayName(source, _player),
                TotalDamage: totalDamage,
                Targets: targetRows));
        try
        {
            // A closed seat (CR 104.3a): one to each target (CR 601.2d), the rest to the first.
            return Prompt<IReadOnlyList<int>>(
                () => targets.Select((_, i) => i == 0 ? Math.Max(totalDamage - (targets.Count - 1), 0) : 1).ToList(),
                ct, typeof(ChooseDamageDivisionCommand));
        }
        catch
        {
            _pendingDamageDivisionTargets = null;
            _pendingPayload = null;
            throw;
        }
    }

    /// <summary>
    /// #4125 — CR 510.1c-d, 702.19b: a person divides a creature's combat
    /// damage. Surfaced as the divide-damage prompt
    /// (<see cref="PromptDto.DamageDivisionView"/> with
    /// <see cref="DamageDivisionViewDto.Combat"/> true) and answered with a
    /// <see cref="ChooseDamageDivisionCommand"/>. The engine asks only when
    /// more than one division is legal, and replaces an illegal answer with
    /// the default (each target's <see cref="DamageDivisionTargetDto.SuggestedAmount"/>).
    /// </summary>
    public Task<IReadOnlyList<int>> ChooseCombatDamageAssignmentAsync(
        GameContext? ctx,
        Majik.Core.Combat.CombatDamageChoice choice,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(choice);
        if (choice.Recipients.Count == 0)
        {
            return Task.FromResult<IReadOnlyList<int>>(Array.Empty<int>());
        }
        if (_pending != null)
        {
            throw new InvalidOperationException("A prompt is already pending.");
        }
        var suggested = Majik.Core.Combat.CombatDamageAssignment.DefaultDivision(choice);
        var targets = choice.Recipients.Select(r => r.Target).ToList();
        var targetRows = choice.Recipients
            .Select((r, i) => new DamageDivisionTargetDto(
                DamageDivisionTargetId(r.Target),
                DamageDivisionTargetName(r.Target, _player),
                LethalDamage: r.Lethal,
                SuggestedAmount: suggested[i]))
            .ToList();
        _pendingDamageDivisionTargets = targets;
        _pendingPayload = new PromptPayload(
            Candidates: null,
            Label: $"Assign {StateSnapshotter.DisplayName(choice.Source, _player)}'s {choice.Total} combat damage",
            DamageDivisionView: new DamageDivisionViewDto(
                SourceCardName: StateSnapshotter.DisplayName(choice.Source, _player),
                TotalDamage: choice.Total,
                Targets: targetRows,
                Combat: true,
                Trample: choice.Trample,
                MinimumPerTarget: 0));
        try
        {
            // A closed seat (CR 104.3a) assigns the division suggested.
            return Prompt<IReadOnlyList<int>>(() => suggested, ct, typeof(ChooseDamageDivisionCommand));
        }
        catch
        {
            _pendingDamageDivisionTargets = null;
            _pendingPayload = null;
            throw;
        }
    }

    private Task<T> Prompt<T>(CancellationToken ct, params Type[] acceptedKinds) =>
        Prompt<T>(whenClosed: null, ct, acceptedKinds);

    /// <param name="whenClosed">The answer a closed seat gives (CR 104.3a) for
    /// a prompt whose type has no decline value of its own: the plainest legal
    /// answer, so that a game that goes on without this player (CR 800.4) is
    /// never cancelled by their leaving. Null: <see cref="Decline{T}"/>'s.</param>
    private Task<T> Prompt<T>(Func<T>? whenClosed, CancellationToken ct, params Type[] acceptedKinds)
    {
        TaskCompletionSource<T> tcs;
        PromptPayload? payload;
        lock (_closeLock)
        {
            if (_pending != null)
            {
                throw new InvalidOperationException("A prompt is already pending.");
            }

            tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_closed)
            {
                // CR 104.3a — the game is over (a player conceded): nobody is
                // asked anything any more. Answer with the decline value so the
                // engine runs straight to its game-over gate.
                ClearPendingState();
                Decline(tcs, whenClosed);
                return tcs.Task;
            }

            ct.Register(() => tcs.TrySetCanceled(ct));
            _pending = tcs;
            _pendingKinds = acceptedKinds;
            _pendingAbort = () => Decline(tcs, whenClosed);
            // Captured with the prompt: an answer clears _pendingPayload, and
            // one can arrive as soon as the first observer has seen the prompt.
            payload = _pendingPayload;
            if (_notice != null)
            {
                payload = (payload ?? new PromptPayload()) with { Notice = _notice };
                _notice = null;
            }
        }

        // The facade publishes its state snapshot, builds the one PromptDto
        // from the captured payload, fans it out, and only then releases
        // waiting submitters.
        try { PromptRaised?.Invoke(acceptedKinds, payload); }
        catch { /* a facade fault must not abort the engine */ }

        // Observers are external code: run them off the engine flow so work
        // they start never counts as the engine (GameFacade reads).
        try { GameFacade.RunOffEngineFlow(() => PromptRequested?.Invoke(acceptedKinds)); }
        catch { /* observer fault must not abort the engine */ }

        return DeliverUnlessClosed(tcs.Task, whenClosed);
    }

    /// <summary>Runs on the engine flow right before <see cref="PromptRequested"/>
    /// fires, with the payload captured when the prompt was raised (set by
    /// <see cref="GameFacade"/>: publish the snapshot, build and fan out the
    /// prompt, release submitters).</summary>
    internal Action<IReadOnlyList<Type>, PromptPayload?>? PromptRaised { get; set; }

    private readonly object _closeLock = new();
    private bool _closed;
    private Action? _pendingAbort;

    /// <summary>True once <see cref="Close"/> ran: every prompt is answered
    /// with its decline value and no <see cref="PromptRequested"/> fires.</summary>
    public bool IsClosed
    {
        get { lock (_closeLock) return _closed; }
    }

    /// <summary>
    /// CR 104.3a — an answer given before a concession but picked up by the
    /// engine after it must not be acted on: the conceder has left the game.
    /// The engine awaits this instead of the answer itself: if the seat has
    /// been closed by the time the answer is handed over, it gets the decline
    /// value (or a cancellation) instead.
    /// </summary>
    private Task<T> DeliverUnlessClosed<T>(Task<T> answer, Func<T>? whenClosed)
    {
        var delivered = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        answer.ContinueWith(t =>
        {
            // Test seam: hold the engine between the answer's acceptance and
            // its pickup, then deliver exactly as below.
            if (BeforeAnswerPickupForTest is { } hold)
            {
                hold().ContinueWith(_ => Hand(t), CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                return;
            }
            Hand(t);
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return delivered.Task;

        void Hand(Task<T> t)
        {
            if (IsClosed && t.IsCompletedSuccessfully)
            {
                Decline(delivered, whenClosed);
                return;
            }
            if (t.IsCanceled) delivered.TrySetCanceled();
            else if (t.IsFaulted) delivered.TrySetException(t.Exception!.InnerExceptions);
            else delivered.TrySetResult(t.Result);
        }
    }

    /// <summary>Test seam: awaited after an answer is accepted and before the
    /// engine picks it up (<see cref="DeliverUnlessClosed"/>).</summary>
    internal Func<Task>? BeforeAnswerPickupForTest { get; set; }

    /// <summary>
    /// CR 104.3a — close every seat AND run <paramref name="whileClosing"/>
    /// (marking the conceder lost) while holding every seat's lock, so no
    /// <see cref="Submit"/> on any seat can be accepted after it, nor
    /// interleave with it. Outstanding prompts are declined after the locks
    /// are released (their continuations run asynchronously).
    /// </summary>
    internal static void CloseAll(IReadOnlyList<RemoteAgent> agents, Action whileClosing)
    {
        var aborts = new List<Action>();
        CloseLocked(agents, 0, whileClosing, aborts);
        foreach (var abort in aborts) abort();

        static void CloseLocked(IReadOnlyList<RemoteAgent> agents, int index, Action whileClosing, List<Action> aborts)
        {
            if (index == agents.Count)
            {
                whileClosing();
                foreach (var agent in agents)
                {
                    if (agent._closed) continue;
                    agent._closed = true;
                    if (agent._pendingAbort is { } abort) aborts.Add(abort);
                    agent.ClearPendingState();
                }
                return;
            }
            lock (agents[index]._closeLock)
            {
                CloseLocked(agents, index + 1, whileClosing, aborts);
            }
        }
    }

    /// <summary>
    /// CR 104.3a — this seat's player conceded (or the game ended by a
    /// concession). Completes the outstanding prompt (if any) with its decline
    /// value — pass priority, keep, no attackers / blockers, cancelled mana
    /// payment, no optional targets, X = 0, mode 0, "no", and for the prompts
    /// that have none the plainest legal answer (the order listed, the cards
    /// left on top, nothing found) — and makes every later prompt resolve the
    /// same way immediately, so the engine never waits on this seat again.
    /// Idempotent.
    /// </summary>
    public void Close()
    {
        Action? abort;
        lock (_closeLock)
        {
            if (_closed) return;
            _closed = true;
            abort = _pendingAbort;
            ClearPendingState();
        }
        abort?.Invoke();
    }

    private void ClearPendingState()
    {
        _pending = null;
        _pendingKinds = null;
        _pendingAbort = null;
        _pendingTriggerOrder = null;
        _pendingLibraryCandidates = null;
        _pendingSurveilPeeked = null;
        _pendingScryPeeked = null;
        _pendingRevealedEligible = null;
        _pendingRevealedOptional = false;
        _pendingBottomCount = null;
        _pendingChoiceCandidates = null;
        _pendingChoiceKind = null;
        _pendingChoiceBounds = null;
        _pendingChoiceTap = null;
        _pendingTargetCandidates = null;
        _pendingTargetMax = null;
        _pendingDamageDivisionTargets = null;
        _pendingModeCount = null;
        _pendingModeUnavailable = null;
        _pendingPayload = null;
        _pendingCombat = null;
        _pendingCastOptions = null;
        _pendingPriorityContext = null;
    }

    // The cast options offered on the pending priority prompt, with the
    // engine objects each one casts with (CastSpellCommand.CastOptionId).
    private IReadOnlyList<CastOption>? _pendingCastOptions;

    // The context of the pending priority prompt: a cast command is checked
    // against the cast dispatcher's own definition resolver on it.
    private GameContext? _pendingPriorityContext;

    /// <summary>The context of the pending priority prompt, for tests that
    /// compare the person's list with the bot's (<see cref="OfferedPriorityActions"/>).</summary>
    internal GameContext? PendingPriorityContext => _pendingPriorityContext;

    private static void Decline<T>(TaskCompletionSource<T> tcs, Func<T>? whenClosed = null)
    {
        if (whenClosed is not null)
        {
            T plain;
            try
            {
                plain = whenClosed();
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
                return;
            }
            tcs.TrySetResult(plain);
            return;
        }

        object? decline = typeof(T) switch
        {
            var t when t == typeof(PriorityAction) => PriorityAction.Pass,
            var t when t == typeof(MulliganDecision) => MulliganDecision.Keep,
            var t when t == typeof(CombatPlan) => CombatPlan.None,
            var t when t == typeof(BlockPlan) => BlockPlan.None,
            var t when t == typeof(Majik.Core.Payments.PaymentAnswer) => Majik.Core.Payments.PaymentAnswer.Cancelled,
            var t when t == typeof(IReadOnlyList<object>) => Array.Empty<object>(),
            var t when t == typeof(bool) => false,
            var t when t == typeof(int) => 0,
            _ => null,
        };
        if (decline is T value)
        {
            tcs.TrySetResult(value);
        }
        else
        {
            // A type no prompt gives a plain answer for: cancel. The engine
            // observes an OperationCanceledException, which the facade's
            // concede path absorbs when the concession ended the game.
            tcs.TrySetCanceled();
        }
    }

    // #4610: IPlayerAgent has no default implementations. RemoteAgent answers these
    // prompts as the interface used to answer for it (BaselineAnswers).

    public Task<Player?> ChoosePlayerAsync(GameContext? ctx, IReadOnlyList<Player> candidates, string label, BotIntent intent = BotIntent.None, CancellationToken ct = default) =>
        BaselineAnswers.ChoosePlayerAsync(this, ctx, candidates, label, intent, ct);

    public Task<ManaColor> ChooseColorAsync(GameContext? ctx, string sourceLabel, ManaColor fallback = ManaColor.White, CancellationToken ct = default) =>
        BaselineAnswers.ChooseColorAsync(this, ctx, sourceLabel, fallback, ct);

    public Task<ICard?> ChooseRevealCardFromHandAsync(GameContext? ctx, IReadOnlyList<ICard> matching, string matchLabel, CancellationToken ct = default) =>
        BaselineAnswers.ChooseRevealCardFromHandAsync(this, ctx, matching, matchLabel, ct);

    public Task<bool> ChooseExploreKeepOnTopAsync(GameContext? ctx, ICard exploringCreature, ICard revealedCard, CancellationToken ct = default) =>
        BaselineAnswers.ChooseExploreKeepOnTopAsync(this, ctx, exploringCreature, revealedCard, ct);

    public Task<bool> ChooseClashTopOrBottomAsync(GameContext? ctx, ICard revealedCard, CancellationToken ct = default) =>
        BaselineAnswers.ChooseClashTopOrBottomAsync(this, ctx, revealedCard, ct);

    public Task<IReadOnlyList<ICard>> ChooseAndOrderFromHandAsync(Player chooser, IReadOnlyList<ICard> candidates, int count, BotIntent intent, CancellationToken ct = default) =>
        BaselineAnswers.ChooseAndOrderFromHandAsync(this, chooser, candidates, count, intent, ct);

    public Task<IReadOnlyList<ICard>> ChooseSubsetToSacrificeAsync(GameContext? ctx, IReadOnlyList<ICard> candidates, int minCount, int maxCount, BotIntent intent = BotIntent.None, CancellationToken ct = default) =>
        BaselineAnswers.ChooseSubsetToSacrificeAsync(this, ctx, candidates, minCount, maxCount, intent, ct);

    public Task<(IReadOnlyList<ICard> PileOne, IReadOnlyList<ICard> PileTwo)> SplitIntoPilesAsync(GameContext? ctx, IReadOnlyList<ICard> objects, BotIntent intent = BotIntent.None, CancellationToken ct = default) =>
        BaselineAnswers.SplitIntoPilesAsync(this, ctx, objects, intent, ct);

    public Task<int> ChoosePileAsync(GameContext? ctx, IReadOnlyList<ICard> pileOne, IReadOnlyList<ICard> pileTwo, string label, BotIntent intent = BotIntent.None, CancellationToken ct = default) =>
        BaselineAnswers.ChoosePileAsync(this, ctx, pileOne, pileTwo, label, intent, ct);

    /// <summary>A seat that answers over a connection: an answer the decision
    /// does not allow is a protocol error, refused and asked again (#4610).</summary>
    public Majik.Core.Decisions.SeatKind Kind => Majik.Core.Decisions.SeatKind.Remote;
}

/// <summary>
/// Extra per-prompt context the engine attaches to an outstanding
/// <see cref="RemoteAgent"/> prompt. Currently used for library-search
/// (CR 701.19a) so the wire <see cref="PromptDto"/> can ship the
/// engine-filtered candidate list + a human-readable kind label without
/// the portal having to re-derive either client-side.
/// </summary>
public sealed record PromptPayload(
    IReadOnlyList<CardSnapshotDto>? Candidates = null,
    string? Label = null,
    /// <summary>
    /// Full snapshot of the searching player's library (top-to-bottom order)
    /// at the time the search prompt fires (CR 701.19a — while searching, a
    /// player may look at their own library). Non-null only on library-search
    /// prompts; null on every other prompt kind.
    /// <para>
    /// <c>Candidates.Select(c =&gt; c.InstanceId)</c> is the engine-filtered
    /// eligible subset — the portal highlights those cards and mutes the rest
    /// so it renders like flipping through the deck.
    /// </para>
    /// <para>
    /// Privacy: the prompt envelope is published only to the searching player
    /// (per-recipient SignalR routing). The full library order is never
    /// broadcast to the opponent or spectators via this path.
    /// </para>
    /// </summary>
    IReadOnlyList<CardSnapshotDto>? LibraryView = null,
    /// <summary>
    /// CR 701.42 — peeked top-N of the surveilling player's library, in
    /// top-to-bottom order. Non-null only on surveil prompts; null on every
    /// other prompt kind. Privacy posture matches <see cref="LibraryView"/>:
    /// shipped per-recipient, never broadcast.
    /// </summary>
    IReadOnlyList<CardSnapshotDto>? SurveilView = null,
    /// <summary>
    /// CR 117.x / 605.1 — Yes/No prompt body (question + optional source
    /// card label + optional Yes/No button overrides). Non-null only on
    /// Yes/No prompts; null on every other prompt kind.
    /// <see cref="GameFacade.BuildPrompt"/> forwards this onto
    /// <see cref="PromptDto.YesNoView"/>.
    /// </summary>
    YesNoViewDto? YesNoView = null,
    /// <summary>
    /// CR 701.15 — reveal-and-choose prompt body (Malevolent Rumble,
    /// Impulse, Sleight of Hand, See the Unwritten, …). Non-null only on
    /// <c>chooseFromRevealed</c> prompts; null on every other prompt kind.
    /// <see cref="GameFacade.BuildPrompt"/> forwards this onto
    /// <see cref="PromptDto.RevealView"/>. Privacy posture matches
    /// <see cref="LibraryView"/>: shipped per-recipient, never broadcast
    /// to opponents or spectators (a reveal-and-choose still privately
    /// surfaces non-eligible cards back to the caster only — Malevolent
    /// Rumble's losers go to the graveyard publicly, but the prompt
    /// itself ships before the moves resolve so the opponent shouldn't
    /// see the candidates yet).
    /// </summary>
    RevealView? RevealView = null,
    /// <summary>
    /// CR 103.4 — number of cards the player must put on the bottom of their
    /// library after a London mulligan (equals the number of mulligans
    /// taken). Non-null only on <c>ChooseCardsToBottomCommand</c> prompts;
    /// null on every other prompt kind. <see cref="GameFacade.BuildPrompt"/>
    /// forwards this onto <see cref="PromptDto.BottomCount"/>.
    /// </summary>
    int? BottomCount = null,
    /// <summary>
    /// CR 700.6 / 701.x — descriptor for a generic declarative choice
    /// (kind / min / max) surfaced via <c>ChooseAsync</c>. Non-null only on
    /// <c>ChoiceCommand</c> prompts; the picking pool rides on
    /// <see cref="Candidates"/>. <see cref="GameFacade.BuildPrompt"/> forwards
    /// this onto <see cref="PromptDto.ChoiceView"/>.
    /// </summary>
    ChoiceViewDto? ChoiceView = null,
    /// <summary>
    /// CR 601.2d / CR 119.4 — divide-damage allocation prompt body (source
    /// name, total, one labelled row per chosen target). Non-null only on
    /// <c>ChooseDamageDivisionCommand</c> prompts; null on every other prompt
    /// kind. <see cref="GameFacade.BuildPrompt"/> forwards this onto
    /// <see cref="PromptDto.DamageDivisionView"/>.
    /// </summary>
    DamageDivisionViewDto? DamageDivisionView = null,
    /// <summary>
    /// CR 115 — players in the resolved target pool (id / name / life). Non-null
    /// only on targets prompts whose pool includes ≥1 player; null otherwise.
    /// <see cref="GameFacade.BuildPrompt"/> forwards this onto
    /// <see cref="Dtos.PromptDto.PlayerCandidates"/>.
    /// </summary>
    IReadOnlyList<Majik.Core.Api.Dtos.PlayerCandidateDto>? PlayerCandidates = null,
    /// <summary>
    /// CR 115 — spells on the stack in the resolved target pool
    /// (id / card name / controller id). Non-null only on targets prompts whose
    /// pool includes >= 1 stack spell; null otherwise.
    /// <see cref="GameFacade.BuildPrompt"/> forwards this onto
    /// <see cref="Dtos.PromptDto.StackCandidates"/>.
    /// </summary>
    IReadOnlyList<Majik.Core.Api.Dtos.StackCandidateDto>? StackCandidates = null,
    /// <summary>
    /// CR 701.20 — peeked top-N of the scrying player's library, in
    /// top-to-bottom order. Non-null only on scry prompts; null on every
    /// other prompt kind. Privacy posture matches <see cref="SurveilView"/>:
    /// shipped per-recipient, never broadcast.
    /// <see cref="GameFacade.BuildPrompt"/> forwards this onto
    /// <see cref="PromptDto.ScryView"/>.
    /// </summary>
    IReadOnlyList<CardSnapshotDto>? ScryView = null,
    /// <summary>
    /// Specific legal actions at a priority window (lands / casts / abilities).
    /// Non-null only on priority prompts. <see cref="GameFacade.BuildPrompt"/>
    /// forwards this onto <see cref="PromptDto.LegalActions"/>.
    /// </summary>
    LegalActionsDto? LegalActions = null,
    /// <summary>
    /// CR 508.1a — engine-supplied eligible attackers. Non-null only on
    /// declare-attackers prompts; forwarded onto <see cref="PromptDto.EligibleAttackerIds"/>.
    /// </summary>
    IReadOnlyList<Guid>? EligibleAttackerIds = null,
    /// <summary>
    /// CR 509.1a — engine-supplied attacking creatures. Non-null only on
    /// declare-blockers prompts; forwarded onto <see cref="PromptDto.AttackerIds"/>.
    /// </summary>
    IReadOnlyList<Guid>? AttackerIds = null,
    /// <summary>
    /// CR 509.1a — engine-supplied eligible blockers. Non-null only on
    /// declare-blockers prompts; forwarded onto <see cref="PromptDto.EligibleBlockerIds"/>.
    /// </summary>
    IReadOnlyList<Guid>? EligibleBlockerIds = null,
    /// <summary>
    /// CR 603.3b — triggers to order. Non-null only on order-triggers prompts;
    /// forwarded onto <see cref="PromptDto.TriggerOptions"/>.
    /// </summary>
    IReadOnlyList<TriggerOptionDto>? TriggerOptions = null,
    /// <summary>CR 107.3 — forwarded onto <see cref="PromptDto.MinX"/>.</summary>
    int? MinX = null,
    /// <summary>Forwarded onto <see cref="PromptDto.MaxX"/>.</summary>
    int? MaxX = null,
    /// <summary>CR 700.2 — forwarded onto <see cref="PromptDto.ModeOptions"/>.</summary>
    IReadOnlyList<ModeOptionDto>? ModeOptions = null,
    /// <summary>Forwarded onto <see cref="PromptDto.MinModes"/>.</summary>
    int? MinModes = null,
    /// <summary>Forwarded onto <see cref="PromptDto.MaxModes"/>.</summary>
    int? MaxModes = null,
    /// <summary>Forwarded onto <see cref="PromptDto.ChoiceOptions"/>.</summary>
    IReadOnlyList<ChoiceOptionDto>? ChoiceOptions = null,
    ManaPaymentViewDto? ManaPayment = null,
    /// <summary>CR 732.1 — the engine's reason for reversing this player's
    /// last cast, forwarded onto <see cref="PromptDto.Notice"/>.</summary>
    string? Notice = null,
    /// <summary>CR 508.1 — forwarded onto <see cref="PromptDto.AttackOptions"/>.</summary>
    IReadOnlyList<AttackOptionDto>? AttackOptions = null,
    /// <summary>CR 509.1b — forwarded onto <see cref="PromptDto.BlockOptions"/>.</summary>
    IReadOnlyList<BlockOptionDto>? BlockOptions = null,
    /// <summary>CR 509.1b — forwarded onto <see cref="PromptDto.AttackerBlockRules"/>.</summary>
    IReadOnlyList<AttackerBlockRuleDto>? AttackerBlockRules = null,
    /// <summary>CR 508.1d / 509.1c — forwarded onto <see cref="PromptDto.RequirementsToObey"/>.</summary>
    int? RequirementsToObey = null,
    /// <summary>#4349, CR 115.1b / 601.2c — forwarded onto <see cref="PromptDto.TargetsView"/>.</summary>
    TargetsViewDto? TargetsView = null,
    /// <summary>#3983, CR 201.3 — forwarded onto <see cref="PromptDto.CardNameView"/>.</summary>
    CardNameViewDto? CardNameView = null);
