using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Keywords;
using Majik.Core.ValueObjects;

namespace Majik.Core.Players.Agents;

/// <summary>
/// Test helper. Pre-queue responses for each choice category; the agent
/// returns them FIFO. Throws if asked for a choice nothing was queued for —
/// a missing script entry is almost always a test bug, not a feature.
/// </summary>
public sealed class ScriptedAgent : IPlayerAgent
{
    /// <summary>Every reason the engine gave for reversing an action this
    /// agent started (CR 732.1), in order.</summary>
    public List<string> ActionsReversed { get; } = new();

    /// <inheritdoc/>
    public void NotifyActionReversed(string reason) => ActionsReversed.Add(reason);

    /// <summary>
    /// What an unscripted question of the turn's routine gets instead of a
    /// throw: pass priority, no attackers, no blockers, mana paid
    /// automatically, triggers in the order listed. Off by default. Targets, X,
    /// modes and yes/no are choices a test makes: they still throw.
    /// </summary>
    public bool PlainAnswers { get; init; }

    private readonly Queue<PriorityAction> _priorityActions = new();
    private readonly Queue<MulliganDecision> _mulligans = new();
    private readonly Queue<IReadOnlyList<object>> _targets = new();
    private readonly Queue<int> _xValues = new();
    private readonly Queue<int> _modes = new();
    private readonly Queue<IReadOnlyList<int>> _modeSets = new();
    private readonly Queue<IReadOnlyList<ITriggeredAbility>> _triggerOrders = new();
    private readonly Queue<Func<Majik.Core.Payments.PaymentRequest, Majik.Core.Payments.PaymentAnswer>> _manaPayments = new();
    private readonly Queue<Func<IReadOnlyList<Permanent>, CombatPlan>> _attackPlans = new();
    private readonly Queue<BlockPlan> _blockPlans = new();
    private readonly Queue<Func<IReadOnlyList<ICard>, IReadOnlyList<ICard>>> _bottomChoices = new();
    private readonly Queue<ScryAction.ScryDecision> _scryDecisions = new();
    private readonly Queue<SurveilAction.SurveilDecision> _surveilDecisions = new();
    private readonly Queue<bool> _exploreKeepOnTop = new();
    private readonly Queue<bool> _clashTopOrBottom = new();
    private readonly Queue<Func<IReadOnlyList<Player>, Player?>> _giftRecipients = new();
    private readonly Queue<bool> _yesNoAnswers = new();
    private readonly Queue<Func<IReadOnlyList<ICard>, ICard?>> _fromHandChoices = new();
    private readonly Queue<Func<IReadOnlyList<ICard>, ICard?>> _fromBattlefieldChoices = new();
    private readonly Queue<Func<IReadOnlyList<ICard>, ICard?>> _fromPileChoices = new();
    private readonly Queue<Func<IReadOnlyList<ICard>, IReadOnlyList<ICard>, ICard?>> _fromRevealedChoices = new();
    private readonly Queue<Func<IReadOnlyList<object>, IReadOnlyList<object>>> _choiceSelectors = new();
    private readonly Queue<Func<int, IReadOnlyList<object>, IReadOnlyList<int>>> _damageDivisions = new();
    private readonly Queue<IReadOnlyList<int>> _combatDivisions = new();

    public void QueuePriority(PriorityAction a) => _priorityActions.Enqueue(a);

    private readonly List<(Majik.Core.StateMachine.StepStateType Step, Func<GameContext, PriorityAction> Act)> _atStep = new();

    /// <summary>
    /// The answer to the next priority prompt this agent gets in
    /// <paramref name="step"/> (one prompt per call, in the order queued),
    /// whatever was asked before it: a test acts in a later step of a turn
    /// (the declare blockers step) without counting the prompts on the way.
    /// <paramref name="act"/> is given the context of that prompt.
    /// </summary>
    public void QueuePriorityAt(Majik.Core.StateMachine.StepStateType step, Func<GameContext, PriorityAction> act)
    {
        ArgumentNullException.ThrowIfNull(act);
        _atStep.Add((step, act));
    }
    public void QueueMulligan(MulliganDecision d) => _mulligans.Enqueue(d);
    public void QueueCardsToBottom(Func<IReadOnlyList<ICard>, IReadOnlyList<ICard>> chooser)
        => _bottomChoices.Enqueue(chooser);
    public void QueueTargets(IReadOnlyList<object> targets) => _targets.Enqueue(targets);
    public void QueueX(int x) => _xValues.Enqueue(x);

    /// <summary>Drop the answers queued for targets, X and the choices of a battlefield pick, a hand pick and a pick from a list, so a refused
    /// attempt that never asked for them leaves nothing behind for the next one.</summary>
    public void DiscardQueuedAnswers()
    {
        _targets.Clear();
        _xValues.Clear();
        _choiceSelectors.Clear();
        _fromBattlefieldChoices.Clear();
        _fromHandChoices.Clear();
    }
    public void QueueMode(int m) => _modes.Enqueue(m);
    /// <summary>Pre-queue the chosen mode SET for a "choose one or more"
    /// modal spell (CR 700.2d). Consumed FIFO by
    /// <see cref="ChooseModesAsync"/>. The order is preserved (the first
    /// entry is the free mode; the rest pay escalate per CR 702.121).</summary>
    public void QueueModes(params int[] modes) => _modeSets.Enqueue(modes.ToList());
    public void QueueTriggerOrder(IReadOnlyList<ITriggeredAbility> order) => _triggerOrders.Enqueue(order);
    /// <summary>The answer to the next payment prompt (CR 601.2g-h).</summary>
    public void QueueMana(Majik.Core.Payments.PaymentAnswer answer) => _manaPayments.Enqueue(_ => answer);

    /// <summary>The answer to the next payment prompt, made from its request.</summary>
    public void QueueMana(Func<Majik.Core.Payments.PaymentRequest, Majik.Core.Payments.PaymentAnswer> answer) =>
        _manaPayments.Enqueue(answer);

    /// <summary>The next payment prompt is answered with the plan these
    /// sources stand for (<see cref="Majik.Core.Payments.PaymentRequest.AnswerFrom"/>).</summary>
    public void QueueManaFrom(params ICard[] sources) => _manaPayments.Enqueue(request => request.AnswerFrom(sources));

    /// <summary><see cref="QueueManaFrom(ICard[])"/>, naming the Phyrexian
    /// symbols paid with life (CR 107.4f).</summary>
    public void QueueManaFrom(IReadOnlyList<ICard> sources, IReadOnlyList<ManaColor>? phyrexianLife = null) =>
        _manaPayments.Enqueue(request => request.AnswerFrom(sources, phyrexianLife));

    /// <summary>Every payment prompt asked so far, in order: what each was
    /// to pay (CR 601.2f-g).</summary>
    public IReadOnlyList<Majik.Core.Payments.PaymentRequest> PaymentsAsked => _paymentsAsked;

    private readonly List<Majik.Core.Payments.PaymentRequest> _paymentsAsked = new();
    public void QueueAttackers(CombatPlan p) => _attackPlans.Enqueue(_ => p);
    /// <summary>Declare attackers from the creatures the engine offers.</summary>
    public void QueueAttackers(Func<IReadOnlyList<Permanent>, CombatPlan> choose) => _attackPlans.Enqueue(choose);
    public void QueueBlockers(BlockPlan p) => _blockPlans.Enqueue(p);
    /// <summary>Pre-queue a Scry decision; falls back to all-bottom when queue is empty.</summary>
    public void QueueScryDecision(ScryAction.ScryDecision d) => _scryDecisions.Enqueue(d);

    /// <summary>
    /// Pre-queue a selector for the declarative <see cref="ChooseAsync"/> sink
    /// (PickOne / PickN / Order). The selector receives the live candidate
    /// pool and returns the chosen subset. Used by tests that need to pick a
    /// candidate other than the default first one — e.g. the MDFC face choice
    /// (CR 712.3), where the front face is candidate[0] and the back face is
    /// candidate[1]. YesNo choices still dequeue a QueueYesNo answer.
    /// </summary>
    public void QueueChoice(Func<IReadOnlyList<object>, IReadOnlyList<object>> selector)
        => _choiceSelectors.Enqueue(selector);

    /// <summary>Convenience: pick the single candidate at <paramref name="index"/>.</summary>
    public void QueueChoiceIndex(int index)
        => _choiceSelectors.Enqueue(c => index >= 0 && index < c.Count
            ? new[] { c[index] }
            : Array.Empty<object>());
    /// <summary>Pre-queue a Surveil decision; falls back to all-graveyard when queue is empty.</summary>
    public void QueueSurveilDecision(SurveilAction.SurveilDecision d) => _surveilDecisions.Enqueue(d);
    /// <summary>Pre-queue the next explore put-back decision (CR 701.40c): <c>true</c> keeps the
    /// revealed non-land card on top of the library, <c>false</c> puts it into the graveyard.
    /// Falls back to keep-on-top (the library-preserving default) when the queue is empty.</summary>
    public void QueueExploreKeepOnTop(bool keepOnTop) => _exploreKeepOnTop.Enqueue(keepOnTop);
    /// <summary>Pre-queue the next clash top-or-bottom decision (CR 701.32c): <c>true</c>
    /// keeps the revealed card on top of the library, <c>false</c> puts it on the bottom.
    /// Falls back to keep-on-top (the library-preserving default) when the queue is empty.</summary>
    public void QueueClashTopOrBottom(bool keepOnTop) => _clashTopOrBottom.Enqueue(keepOnTop);
    /// <summary>Pre-queue a Bloomburrow Gift recipient picker (CR 701.59); receives the live opponent
    /// pool and returns the chosen recipient or <c>null</c> to decline. Falls back to decline when
    /// the queue is empty (matches the legacy <see cref="IPlayerAgent"/> default).</summary>
    public void QueueGiftRecipient(Func<IReadOnlyList<Player>, Player?> chooser) => _giftRecipients.Enqueue(chooser);
    /// <summary>Convenience: pre-queue a single fixed gift recipient (or decline-null).</summary>
    public void QueueGiftRecipient(Player? recipient) => _giftRecipients.Enqueue(_ => recipient);
    /// <summary>Pre-queue a Yes/No answer for the next
    /// <see cref="IPlayerAgent.ChooseYesNoAsync"/> call. Throws if the
    /// queue is empty — a missing entry is almost always a test bug.</summary>
    public void QueueYesNo(bool answer) => _yesNoAnswers.Enqueue(answer);
    /// <summary>Pre-queue a hand-pick chooser for the next
    /// <see cref="IPlayerAgent.ChooseFromHandAsync"/> call; the chooser
    /// receives the live candidate list and returns the picked card or
    /// <c>null</c> to decline. Falls back to deterministic first-pick
    /// when no chooser is queued (matches
    /// <see cref="BaselineAnswers"/>).</summary>
    public void QueueFromHand(Func<IReadOnlyList<ICard>, ICard?> chooser) => _fromHandChoices.Enqueue(chooser);
    /// <summary>Convenience: pre-queue a single fixed hand pick (or decline-null).</summary>
    public void QueueFromHand(ICard? pick) => _fromHandChoices.Enqueue(_ => pick);
    /// <summary>Pre-queue a battlefield-pick chooser for the next
    /// <see cref="IPlayerAgent.ChooseFromBattlefieldAsync"/> call; the
    /// chooser receives the live candidate list and returns the picked
    /// permanent or <c>null</c> to decline. Falls back to deterministic
    /// first-pick when no chooser is queued (matches the default
    /// interface implementation).</summary>
    public void QueueFromBattlefield(Func<IReadOnlyList<ICard>, ICard?> chooser) => _fromBattlefieldChoices.Enqueue(chooser);
    /// <summary>Convenience: pre-queue a single fixed battlefield pick (or decline-null).</summary>
    public void QueueFromBattlefield(ICard? pick) => _fromBattlefieldChoices.Enqueue(_ => pick);
    /// <summary>Pre-queue a pile-pick chooser for the next
    /// <see cref="IPlayerAgent.ChooseFromPileAsync"/> call; the chooser
    /// receives the live candidate list and returns the picked card or
    /// <c>null</c> to decline. Falls back to deterministic first-pick
    /// when no chooser is queued (matches
    /// <see cref="BaselineAnswers"/>). Used by wish-tutor (CR 408) and other "card from
    /// outside the game" surfaces (Burning Wish / Mastermind's Acquisition
    /// mode 2 / Karn the Great Creator's -2).</summary>
    public void QueueFromPile(Func<IReadOnlyList<ICard>, ICard?> chooser) => _fromPileChoices.Enqueue(chooser);
    /// <summary>Convenience: pre-queue a single fixed pile pick (or decline-null).</summary>
    public void QueueFromPile(ICard? pick) => _fromPileChoices.Enqueue(_ => pick);
    /// <summary>Pre-queue a reveal-and-choose chooser for the next
    /// <see cref="IPlayerAgent.ChooseFromRevealedAsync"/> call. The
    /// chooser receives the full revealed list + the eligible subset and
    /// returns the picked card or <c>null</c> to decline. Falls back to
    /// deterministic first-eligible pick when no chooser is queued
    /// (matches <see cref="BaselineAnswers"/> + the historical
    /// FirstOrDefault auto-pick). Used by Malevolent Rumble / Impulse /
    /// See the Unwritten and friends (CR 701.15).</summary>
    public void QueueFromRevealed(Func<IReadOnlyList<ICard>, IReadOnlyList<ICard>, ICard?> chooser)
        => _fromRevealedChoices.Enqueue(chooser);
    /// <summary>Convenience: pre-queue a single fixed reveal-and-choose pick
    /// (or decline-null).</summary>
    public void QueueFromRevealed(ICard? pick) => _fromRevealedChoices.Enqueue((_, _) => pick);

    private readonly Queue<string> _cardNames = new();

    /// <summary>#3983 — pre-queue the answer to the next "choose a card name"
    /// question. With none queued, the first suggested name (the bot's answer).</summary>
    public void QueueCardName(string name) => _cardNames.Enqueue(name);

    public Task<string> ChooseCardNameAsync(GameContext? ctx, CardNameRequest request, CancellationToken ct = default) =>
        Task.FromResult(_cardNames.Count > 0 ? _cardNames.Dequeue()
            : request.Suggested.Count > 0 ? request.Suggested[0] : string.Empty);

    public Task<PriorityAction> ChoosePriorityActionAsync(GameContext ctx, CancellationToken ct = default)
    {
        var at = _atStep.FindIndex(q => q.Step == ctx.CurrentPhase);
        if (at < 0) return Task.FromResult(PopOr(_priorityActions, "priority", () => PriorityAction.Pass));
        var act = _atStep[at].Act;
        _atStep.RemoveAt(at);
        return Task.FromResult(act(ctx));
    }

    public Task<MulliganDecision> ChooseMulliganAsync(GameContext ctx, IReadOnlyList<ICard> hand, int mulligansTaken, CancellationToken ct = default)
        => Task.FromResult(PopOr(_mulligans, "mulligan", () => MulliganDecision.Keep));

    public Task<IReadOnlyList<ICard>> ChooseCardsToBottomAsync(GameContext ctx, IReadOnlyList<ICard> hand, int countToBottom, CancellationToken ct = default)
    {
        if (countToBottom == 0) return Task.FromResult<IReadOnlyList<ICard>>(Array.Empty<ICard>());
        var chooser = Pop(_bottomChoices, "bottom cards");
        return Task.FromResult(chooser(hand));
    }

    /// <summary>Every target request this agent was asked, in order (test inspection).</summary>
    public List<TargetRequest> TargetRequestsSeen { get; } = new();

    public Task<IReadOnlyList<object>> ChooseTargetsAsync(GameContext ctx, TargetRequest request, CancellationToken ct = default)
    {
        TargetRequestsSeen.Add(request);
        return Task.FromResult(Pop(_targets, "targets"));
    }

    public Task<int> ChooseXAsync(GameContext ctx, ICard source, CancellationToken ct = default)
        => Task.FromResult(Pop(_xValues, "X"));

    /// <summary>
    /// Pre-queue a damage-division split for the next
    /// <see cref="IPlayerAgent.ChooseDamageDivisionAsync"/> call (CR 601.2d).
    /// The chooser receives the total damage + the chosen target tokens and
    /// returns the per-target amount list (index-aligned with the targets). When
    /// no chooser is queued the agent falls back to the even-split default
    /// (matching the <see cref="IPlayerAgent"/> shim) so existing tests that
    /// don't care about the split keep passing.
    /// </summary>
    public void QueueDamageDivision(Func<int, IReadOnlyList<object>, IReadOnlyList<int>> chooser)
        => _damageDivisions.Enqueue(chooser);

    /// <summary>Convenience: pre-queue a fixed per-target split.</summary>
    public void QueueDamageDivision(params int[] amounts)
        => _damageDivisions.Enqueue((_, _) => amounts.ToList());

    /// <summary>#4125 — queue a combat damage division (CR 510.1c-d), one
    /// amount per recipient; with none queued the default is used.</summary>
    public void QueueCombatDamage(params int[] amounts) => _combatDivisions.Enqueue(amounts);

    /// <summary>#4125 — every combat damage choice this agent was asked.</summary>
    public List<Majik.Core.Combat.CombatDamageChoice> CombatDamageAsked { get; } = new();

    public Task<IReadOnlyList<int>> ChooseCombatDamageAssignmentAsync(
        GameContext? ctx, Majik.Core.Combat.CombatDamageChoice choice, CancellationToken ct = default)
    {
        CombatDamageAsked.Add(choice);
        return Task.FromResult(_combatDivisions.Count > 0
            ? _combatDivisions.Dequeue()
            : Majik.Core.Combat.CombatDamageAssignment.DefaultDivision(choice));
    }

    public Task<IReadOnlyList<int>> ChooseDamageDivisionAsync(
        GameContext? ctx, ICard source, int totalDamage,
        IReadOnlyList<object> targets, CancellationToken ct = default)
    {
        if (_damageDivisions.Count > 0)
        {
            var chooser = _damageDivisions.Dequeue();
            return Task.FromResult(chooser(totalDamage, targets));
        }
        // No script entry — even split (remainder front-loaded), matching the
        // IPlayerAgent default + the historical even-split behaviour.
        return Task.FromResult(DamageDivisionDefaults.EvenSplit(totalDamage, targets.Count));
    }

    public Task<int> ChooseModeAsync(
        GameContext ctx,
        IReadOnlyList<string> modes,
        IReadOnlyList<BotIntent>? modeIntents = null,
        CancellationToken ct = default)
        => Task.FromResult(Pop(_modes, "mode"));

    public Task<IReadOnlyList<int>> ChooseModesAsync(
        GameContext ctx,
        IReadOnlyList<string> modes,
        int minModes,
        int maxModes,
        IReadOnlyList<BotIntent>? modeIntents = null,
        CancellationToken ct = default)
        => Task.FromResult(Pop(_modeSets, "modes"));

    public Task<IReadOnlyList<ITriggeredAbility>> OrderTriggersAsync(GameContext ctx, IReadOnlyList<ITriggeredAbility> mine, CancellationToken ct = default)
        => Task.FromResult(PopOr(_triggerOrders, "trigger order", () => mine));

    public Task<Majik.Core.Payments.PaymentAnswer> ChoosePaymentAsync(
        GameContext ctx, Majik.Core.Payments.PaymentRequest request, CancellationToken ct = default)
    {
        _paymentsAsked.Add(request);
        return Task.FromResult(PopOr(_manaPayments, "mana", () => r => r.OrBackOut(Majik.Core.Payments.PaymentAnswer.Proposed))(request));
    }

    public Task<CombatPlan> DeclareAttackersAsync(GameContext ctx, IReadOnlyList<Permanent> eligibleAttackers, CancellationToken ct = default)
        => Task.FromResult(PopOr(_attackPlans, "attackers", () => _ => CombatPlan.None)(eligibleAttackers));

    public Task<BlockPlan> DeclareBlockersAsync(GameContext ctx, IReadOnlyList<Permanent> attackers, IReadOnlyList<Permanent> eligibleBlockers, CancellationToken ct = default)
        => Task.FromResult(PopOr(_blockPlans, "blockers", () => BlockPlan.None));

    public Task<ScryAction.ScryDecision> ChooseScryDecisionAsync(
        GameContext? ctx, IReadOnlyList<ICard> peeked, CancellationToken ct = default)
    {
        if (_scryDecisions.Count > 0)
            return Task.FromResult(_scryDecisions.Dequeue());
        // Default: all peeked cards to bottom (matching pre-agent behaviour).
        return Task.FromResult(new ScryAction.ScryDecision(
            ToBottom: peeked.ToList(),
            TopOrder: Array.Empty<ICard>()));
    }

    public Task<SurveilAction.SurveilDecision> ChooseSurveilDecisionAsync(
        GameContext? ctx, IReadOnlyList<ICard> peeked, CancellationToken ct = default)
    {
        if (_surveilDecisions.Count > 0)
            return Task.FromResult(_surveilDecisions.Dequeue());
        // Default: all peeked cards to graveyard (matching pre-agent behaviour).
        return Task.FromResult(new SurveilAction.SurveilDecision(
            ToGraveyard: peeked.ToList(),
            TopOrder: Array.Empty<ICard>()));
    }

    public Task<bool> ChooseExploreKeepOnTopAsync(
        GameContext? ctx, ICard exploringCreature, ICard revealedCard, CancellationToken ct = default)
    {
        if (_exploreKeepOnTop.Count > 0)
            return Task.FromResult(_exploreKeepOnTop.Dequeue());
        // Default: keep the revealed card on top of the library (the
        // library-preserving default — matches the IPlayerAgent shim and the
        // scry/surveil "minimal disruption" postures).
        return Task.FromResult(true);
    }

    public Task<bool> ChooseClashTopOrBottomAsync(
        GameContext? ctx, ICard revealedCard, CancellationToken ct = default)
    {
        if (_clashTopOrBottom.Count > 0)
            return Task.FromResult(_clashTopOrBottom.Dequeue());
        // Default: keep the revealed card on top of the library (the
        // library-preserving default — matches the IPlayerAgent shim and the
        // explore/scry/surveil "minimal disruption" postures).
        return Task.FromResult(true);
    }

    private readonly Queue<Func<IReadOnlyList<ICard>, ICard?>> _libraryPicks = new();

    /// <summary>Every library search this agent was asked about, in order:
    /// the cards offered and the prompt's label (CR 701.19).</summary>
    public List<(IReadOnlyList<ICard> Candidates, string KindLabel)> LibraryPicksSeen { get; } = new();

    /// <summary>The answer to the next library search: a card of the ones
    /// offered, or null to find nothing (CR 701.19b). With nothing queued the
    /// first card offered is found.</summary>
    public void QueueLibraryPick(Func<IReadOnlyList<ICard>, ICard?> chooser) => _libraryPicks.Enqueue(chooser);

    public Task<ICard?> ChooseLibraryPickAsync(
        GameContext? ctx, IReadOnlyList<ICard> candidates, string kindLabel, bool optional, CancellationToken ct = default)
    {
        LibraryPicksSeen.Add((candidates.ToList(), kindLabel));
        if (_libraryPicks.Count == 0) return Task.FromResult<ICard?>(candidates.Count > 0 ? candidates[0] : null);
        var pick = _libraryPicks.Dequeue()(candidates);
        if (pick is not null && !candidates.Any(c => ReferenceEquals(c, pick)))
            throw new InvalidOperationException($"ScriptedAgent: the queued library pick {pick.Name} was not offered ({kindLabel}).");
        return Task.FromResult(pick);
    }

    private readonly Queue<int> _replacementOrders = new();

    /// <summary>CR 616.1 — queue the index of the order to pick the next time
    /// this seat orders replacement effects. Unqueued: the first order.</summary>
    public void QueueReplacementOrder(int index) => _replacementOrders.Enqueue(index);

    /// <summary>CR 616.1 — the orders this seat was offered, each time it was
    /// asked to order replacement effects.</summary>
    public List<IReadOnlyList<string>> ReplacementOrdersAsked { get; } = new();

    public Task<int> ChooseReplacementOrderAsync(
        GameContext ctx, IReadOnlyList<string> orders, CancellationToken ct = default)
    {
        ReplacementOrdersAsked.Add(orders);
        return Task.FromResult(_replacementOrders.Count > 0 ? _replacementOrders.Dequeue() : 0);
    }

    /// <summary>The yes/no questions this seat was asked, in order.</summary>
    public List<string> YesNoAsked { get; } = new();

    public Task<bool> ChooseYesNoAsync(
        string question, BotIntent intent, CancellationToken ct = default)
    {
        YesNoAsked.Add(question);
        return Task.FromResult(Pop(_yesNoAnswers, $"yes/no ({question})"));
    }

    /// <summary>
    /// PLAN 01 (Slice C) — declarative choice sink. Yes/No dequeues a queued
    /// answer (throws if none queued — a missing entry is a test bug, matching
    /// <see cref="ChooseYesNoAsync(string,BotIntent,CancellationToken)"/>);
    /// PickOne/PickN return the first candidate(s) (or decline when optional
    /// with no candidates).
    /// </summary>
    public Task<IReadOnlyList<object>> ChooseAsync(
        GameContext ctx, ChoiceRequest req, CancellationToken ct = default)
    {
        var candidates = req.Candidates ?? Array.Empty<object>();
        if (req.Kind == ChoiceKind.YesNo)
        {
            var yes = Pop(_yesNoAnswers, "yes/no");
            IReadOnlyList<object> r = yes
                ? (candidates.Count > 0 ? new[] { candidates[0] } : new object[] { true })
                : Array.Empty<object>();
            return Task.FromResult(r);
        }
        if (req.Optional && candidates.Count == 0)
            return Task.FromResult<IReadOnlyList<object>>(Array.Empty<object>());
        // A queued selector takes precedence for PickOne / PickN / Order so
        // tests can pick a non-default candidate (e.g. the MDFC back face,
        // CR 712.3). Falls through to the legacy defaults when none queued.
        if (_choiceSelectors.Count > 0)
        {
            var selector = _choiceSelectors.Dequeue();
            return Task.FromResult(selector(candidates));
        }
        // PLAN 01 (Slice G) — the Bloomburrow Gift recipient prompt (CR 701.59)
        // is an optional PickOne over the opponent Player pool. It used to live
        // on the bespoke ChooseGiftRecipientAsync; now it flows here. Preserve
        // the historical scripted semantics: dequeue a QueueGiftRecipient pick
        // when one is queued, otherwise DECLINE (the legacy default) rather than
        // auto-promising the first opponent.
        if (req.Optional && candidates.Count > 0 && candidates.All(c => c is Player))
        {
            if (_giftRecipients.Count > 0)
            {
                var chooser = _giftRecipients.Dequeue();
                var opponents = candidates.Cast<Player>().ToList();
                var pick = chooser(opponents);
                return Task.FromResult<IReadOnlyList<object>>(
                    pick != null ? new object[] { pick } : Array.Empty<object>());
            }
            // No queued gift pick — decline (matches the legacy default).
            return Task.FromResult<IReadOnlyList<object>>(Array.Empty<object>());
        }
        var take = Math.Max(req.Min, candidates.Count > 0 ? 1 : 0);
        IReadOnlyList<object> picked = candidates.Take(Math.Min(take, candidates.Count)).ToList();
        return Task.FromResult(picked);
    }

    public Task<ICard?> ChooseFromHandAsync(
        Player chooser, IReadOnlyList<ICard> candidates, bool optional, BotIntent intent, CancellationToken ct = default)
    {
        if (_fromHandChoices.Count == 0)
        {
            // No script entry queued — fall back to the deterministic
            // default (first candidate, or null when empty). Matches the
            // IPlayerAgent default and the pre-agent behaviour every
            // retrofitted factory used.
            return Task.FromResult<ICard?>(candidates.Count > 0 ? candidates[0] : null);
        }
        var chooserFn = _fromHandChoices.Dequeue();
        return Task.FromResult(chooserFn(candidates));
    }

    public Task<ICard?> ChooseFromBattlefieldAsync(
        Player chooser, IReadOnlyList<ICard> candidates, bool optional, BotIntent intent, CancellationToken ct = default)
    {
        if (_fromBattlefieldChoices.Count == 0)
        {
            // No script entry queued — fall back to the deterministic
            // default (first candidate, or null when empty). Matches the
            // IPlayerAgent default.
            return Task.FromResult<ICard?>(candidates.Count > 0 ? candidates[0] : null);
        }
        var chooserFn = _fromBattlefieldChoices.Dequeue();
        return Task.FromResult(chooserFn(candidates));
    }

    public Task<ICard?> ChooseFromPileAsync(
        Player chooser, IReadOnlyList<ICard> candidates, string pileLabel, bool optional, BotIntent intent, CancellationToken ct = default)
    {
        if (_fromPileChoices.Count == 0)
        {
            // No script entry queued — fall back to the deterministic
            // default (first candidate, or null when empty). Matches the
            // IPlayerAgent default.
            return Task.FromResult<ICard?>(candidates.Count > 0 ? candidates[0] : null);
        }
        var chooserFn = _fromPileChoices.Dequeue();
        return Task.FromResult(chooserFn(candidates));
    }

    public Task<ICard?> ChooseFromRevealedAsync(
        GameContext? ctx,
        IReadOnlyList<ICard> revealed,
        IReadOnlyList<ICard> eligible,
        bool optional,
        string label,
        CancellationToken ct = default)
    {
        if (_fromRevealedChoices.Count == 0)
        {
            // No script entry queued — fall back to the deterministic
            // default (first eligible, or null when empty). Matches the
            // IPlayerAgent default + the historical FirstOrDefault
            // auto-pick in every retrofitted factory.
            return Task.FromResult<ICard?>(eligible.Count > 0 ? eligible[0] : null);
        }
        var chooserFn = _fromRevealedChoices.Dequeue();
        return Task.FromResult(chooserFn(revealed, eligible));
    }

    private T PopOr<T>(Queue<T> q, string what, Func<T> plain) =>
        q.Count == 0 && PlainAnswers ? plain() : Pop(q, what);

    private static T Pop<T>(Queue<T> q, string what)
    {
        if (q.Count == 0)
        {
            throw new InvalidOperationException(
                $"ScriptedAgent asked for {what} but no response was queued.");
        }

        return q.Dequeue();
    }

    // #4610: IPlayerAgent has no default implementations. ScriptedAgent answers these
    // prompts as the interface used to answer for it (BaselineAnswers).

    public bool WantsSynthesizedTargetCandidates => false;

    public Majik.Core.Decisions.SeatKind Kind => Majik.Core.Decisions.SeatKind.Bot;

    public bool RepromptsAfterReversal => false;

    public Task<Player?> ChoosePlayerAsync(GameContext? ctx, IReadOnlyList<Player> candidates, string label, BotIntent intent = BotIntent.None, CancellationToken ct = default) =>
        BaselineAnswers.ChoosePlayerAsync(this, ctx, candidates, label, intent, ct);

    public Task<ManaColor> ChooseColorAsync(GameContext? ctx, string sourceLabel, ManaColor fallback = ManaColor.White, CancellationToken ct = default) =>
        BaselineAnswers.ChooseColorAsync(this, ctx, sourceLabel, fallback, ct);

    public Task<ICard?> ChooseRevealCardFromHandAsync(GameContext? ctx, IReadOnlyList<ICard> matching, string matchLabel, CancellationToken ct = default) =>
        BaselineAnswers.ChooseRevealCardFromHandAsync(this, ctx, matching, matchLabel, ct);

    public Task<string> ChooseCardNameAsync(GameContext? ctx, IReadOnlyList<string> suggested, string constraintLabel, string fallback = "", CancellationToken ct = default) =>
        BaselineAnswers.ChooseCardNameAsync(this, ctx, suggested, constraintLabel, fallback, ct);

    public Task<int> ChooseModeAmongAsync(GameContext ctx, IReadOnlyList<string> modes, IReadOnlyList<string?> unavailableReasons, IReadOnlyList<BotIntent>? modeIntents = null, CancellationToken ct = default) =>
        BaselineAnswers.ChooseModeAmongAsync(this, ctx, modes, unavailableReasons, modeIntents, ct);

    public Task<IReadOnlyList<int>> ChooseModesAmongAsync(GameContext ctx, IReadOnlyList<string> modes, int minModes, int maxModes, IReadOnlyList<string?> unavailableReasons, IReadOnlyList<BotIntent>? modeIntents = null, CancellationToken ct = default) =>
        BaselineAnswers.ChooseModesAmongAsync(this, ctx, modes, minModes, maxModes, unavailableReasons, modeIntents, ct);

    public Task<bool> ChooseYesNoAsync(GameContext? ctx, string question, string? sourceCardName, CancellationToken ct = default) =>
        BaselineAnswers.ChooseYesNoAsync(this, ctx, question, sourceCardName, ct);

    public Task<bool> ChooseOptionalAsync(string question, BotIntent intent, string? sourceCardName, CancellationToken ct = default) =>
        BaselineAnswers.ChooseOptionalAsync(this, question, intent, sourceCardName, ct);

    public Task<bool> ChooseToPayAsync(GameContext? ctx, PaymentOffer offer, CancellationToken ct = default) =>
        BaselineAnswers.ChooseToPayAsync(this, ctx, offer, ct);

    public Task<IReadOnlyList<ICard>> ChooseAndOrderFromHandAsync(Player chooser, IReadOnlyList<ICard> candidates, int count, BotIntent intent, CancellationToken ct = default) =>
        BaselineAnswers.ChooseAndOrderFromHandAsync(this, chooser, candidates, count, intent, ct);

    public Task<IReadOnlyList<ICard>> ChooseSubsetToSacrificeAsync(GameContext? ctx, IReadOnlyList<ICard> candidates, int minCount, int maxCount, BotIntent intent = BotIntent.None, CancellationToken ct = default) =>
        BaselineAnswers.ChooseSubsetToSacrificeAsync(this, ctx, candidates, minCount, maxCount, intent, ct);

    public Task<(IReadOnlyList<ICard> PileOne, IReadOnlyList<ICard> PileTwo)> SplitIntoPilesAsync(GameContext? ctx, IReadOnlyList<ICard> objects, BotIntent intent = BotIntent.None, CancellationToken ct = default) =>
        BaselineAnswers.SplitIntoPilesAsync(this, ctx, objects, intent, ct);

    public Task<int> ChoosePileAsync(GameContext? ctx, IReadOnlyList<ICard> pileOne, IReadOnlyList<ICard> pileTwo, string label, BotIntent intent = BotIntent.None, CancellationToken ct = default) =>
        BaselineAnswers.ChoosePileAsync(this, ctx, pileOne, pileTwo, label, intent, ct);
}
