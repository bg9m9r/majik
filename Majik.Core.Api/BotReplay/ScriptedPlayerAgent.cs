using Majik.Core.Decisions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;

namespace Majik.Core.Api.BotReplay;

/// <summary>
/// Replay-side bot agent: answers every bot prompt by dequeuing the next
/// <see cref="BotDecisionRecord"/> from the match's recorded stream, asserting
/// the kind matches, and decoding the Id-level payload against the rebuilt
/// facade's live objects. NOTHING is recomputed — wall-clock-nondeterministic
/// search (MCTS) replays its original answers verbatim.
///
/// <para>A kind mismatch or a decode miss throws
/// <see cref="InvalidOperationException"/>, which surfaces as the replay's
/// existing graceful stop (rehydrate fails; the match is lost, never wedged).</para>
///
/// <para><b>Live-edge handoff:</b> once the script is exhausted the agent
/// falls through to <paramref name="continuation"/> — the fresh
/// <see cref="RecordingPlayerAgent"/>-wrapped live bot, whose
/// <c>startSeq</c> continues the stream at <c>script.Count</c>. The handoff
/// is composed in (not swapped in after replay) because
/// <c>GameFacade</c> agents cannot be replaced once the game has started,
/// and the rebuilt game may prompt the bot again before (or the instant)
/// replay returns. With no continuation, exhaustion throws — the strict
/// posture for pure-replay scenarios.</para>
///
/// <para><b>Old streams:</b> a stream recorded before entry questions existed is never completed
/// with a fresh answer to one (<see cref="OutdatedBotStreamException"/>).</para>
/// </summary>
public sealed class ScriptedPlayerAgent : IPlayerAgent, IEntryDecisionAgent
{
    Task<T> IEntryDecisionAgent.DecideEntryAsync<T>(Decision<T> decision, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_script.Count > 0 && !_live && (Exhausted ? _script[^1] : _script[_next]).Version == 0)
            throw new OutdatedBotStreamException(_next);
        return Next(BotDecisionKind.Entry) is { } payload
            ? Task.FromResult(BotDecisionCodec.DecodeEntryAnswer(payload, decision))
            : IEntryDecisionAgent.DecideWith(_continuation!, decision, ct);
    }

    private readonly IReadOnlyList<BotDecisionRecord> _script;
    private readonly IPlayerAgent? _continuation;
    private int _next;

    // The continuation has answered: the game is past what was recorded.
    private bool _live;

    public ScriptedPlayerAgent(
        IReadOnlyList<BotDecisionRecord> script,
        IPlayerAgent? continuation = null)
    {
        _script = script ?? throw new ArgumentNullException(nameof(script));
        _continuation = continuation;
    }

    /// <summary>How many recorded decisions have been consumed so far.</summary>
    public int Consumed => _next;

    /// <summary>The live-edge fall-through agent (typically a
    /// <see cref="RecordingPlayerAgent"/> over the live bot), or null in the
    /// strict pure-replay posture. Exposed for installation-seam tests.</summary>
    public IPlayerAgent? Continuation => _continuation;

    /// <summary>True once every recorded decision has been replayed.</summary>
    public bool Exhausted => _next >= _script.Count;

    /// <summary>
    /// Dequeue the next record for <paramref name="kind"/>, or null when the
    /// script is exhausted AND a continuation exists (live-edge fall-through).
    /// </summary>
    private BotDecisionPayload? Next(BotDecisionKind kind)
    {
        if (_next >= _script.Count)
        {
            if (_continuation != null)
            {
                _live = true;
                return null;
            }
            throw new InvalidOperationException(
                $"Bot-decision stream exhausted at botSeq {_next} but the replay raised " +
                $"another bot prompt ({kind}) — recorded stream is incomplete (desync).");
        }

        var record = _script[_next];
        if (record.Kind != kind)
        {
            throw new InvalidOperationException(
                $"Bot-decision stream desync at botSeq {record.BotSeq}: recorded kind " +
                $"'{record.Kind}' but the replay prompt asks for '{kind}'.");
        }

        _next++;
        return record.Payload;
    }

    public Task<PriorityAction> ChoosePriorityActionAsync(GameContext ctx, CancellationToken ct = default)
        => Next(BotDecisionKind.Priority) is { } p
            ? Task.FromResult(BotDecisionCodec.DecodePriority(p, ctx, ctx.Self))
            : _continuation!.ChoosePriorityActionAsync(ctx, ct);

    public Task<MulliganDecision> ChooseMulliganAsync(
        GameContext ctx, IReadOnlyList<ICard> hand, int mulligansTaken, CancellationToken ct = default)
        => Next(BotDecisionKind.Mulligan) is { } p
            ? Task.FromResult(BotDecisionCodec.DecodeMulligan(p))
            : _continuation!.ChooseMulliganAsync(ctx, hand, mulligansTaken, ct);

    public Task<IReadOnlyList<ICard>> ChooseCardsToBottomAsync(
        GameContext ctx, IReadOnlyList<ICard> hand, int countToBottom, CancellationToken ct = default)
        => Next(BotDecisionKind.CardsToBottom) is { } p
            ? Task.FromResult(BotDecisionCodec.DecodeCardsToBottom(p, hand))
            : _continuation!.ChooseCardsToBottomAsync(ctx, hand, countToBottom, ct);

    public Task<IReadOnlyList<object>> ChooseTargetsAsync(
        GameContext ctx, TargetRequest request, CancellationToken ct = default)
        => Next(BotDecisionKind.Targets) is { } p
            ? Task.FromResult(BotDecisionCodec.DecodeTargets(p, ctx))
            : _continuation!.ChooseTargetsAsync(ctx, request, ct);

    public Task<int> ChooseXAsync(GameContext ctx, ICard source, CancellationToken ct = default)
        => Next(BotDecisionKind.X) is { } p
            ? Task.FromResult(BotDecisionCodec.DecodeX(p))
            : _continuation!.ChooseXAsync(ctx, source, ct);

    public Task<int> ChooseModeAsync(
        GameContext ctx,
        IReadOnlyList<string> modes,
        IReadOnlyList<BotIntent>? modeIntents = null,
        CancellationToken ct = default)
        => Next(BotDecisionKind.Mode) is { } p
            ? Task.FromResult(BotDecisionCodec.DecodeMode(p))
            : _continuation!.ChooseModeAsync(ctx, modes, modeIntents, ct);

    public Task<IReadOnlyList<ITriggeredAbility>> OrderTriggersAsync(
        GameContext ctx, IReadOnlyList<ITriggeredAbility> mine, CancellationToken ct = default)
        => Next(BotDecisionKind.TriggerOrder) is { } p
            ? Task.FromResult(BotDecisionCodec.DecodeTriggerOrder(p, mine))
            : _continuation!.OrderTriggersAsync(ctx, mine, ct);

    public Task<Majik.Core.Payments.PaymentAnswer> ChoosePaymentAsync(
        GameContext ctx, Majik.Core.Payments.PaymentRequest request, CancellationToken ct = default)
        => Next(BotDecisionKind.ManaSources) is { } p
            ? Task.FromResult(BotDecisionCodec.DecodePayment(p, ctx, request))
            : _continuation!.ChoosePaymentAsync(ctx, request, ct);

    public Task<CombatPlan> DeclareAttackersAsync(
        GameContext ctx, IReadOnlyList<Permanent> eligibleAttackers, CancellationToken ct = default)
        => Next(BotDecisionKind.Attackers) is { } p
            ? Task.FromResult(BotDecisionCodec.DecodeAttackers(p, ctx, eligibleAttackers))
            : _continuation!.DeclareAttackersAsync(ctx, eligibleAttackers, ct);

    public Task<BlockPlan> DeclareBlockersAsync(
        GameContext ctx, IReadOnlyList<Permanent> attackers, IReadOnlyList<Permanent> eligibleBlockers,
        CancellationToken ct = default)
        => Next(BotDecisionKind.Blockers) is { } p
            ? Task.FromResult(BotDecisionCodec.DecodeBlockers(p, attackers, eligibleBlockers))
            : _continuation!.DeclareBlockersAsync(ctx, attackers, eligibleBlockers, ct);

    public Task<ScryAction.ScryDecision> ChooseScryDecisionAsync(
        GameContext? ctx, IReadOnlyList<ICard> peeked, CancellationToken ct = default)
        => Next(BotDecisionKind.Scry) is { } p
            ? Task.FromResult(BotDecisionCodec.DecodeScry(p, peeked))
            : _continuation!.ChooseScryDecisionAsync(ctx, peeked, ct);

    public Task<SurveilAction.SurveilDecision> ChooseSurveilDecisionAsync(
        GameContext? ctx, IReadOnlyList<ICard> peeked, CancellationToken ct = default)
        => Next(BotDecisionKind.Surveil) is { } p
            ? Task.FromResult(BotDecisionCodec.DecodeSurveil(p, peeked))
            : _continuation!.ChooseSurveilDecisionAsync(ctx, peeked, ct);

    public Task<ICard?> ChooseLibraryPickAsync(
        GameContext? ctx, IReadOnlyList<ICard> candidates, string kindLabel, bool optional, CancellationToken ct = default)
        => Next(BotDecisionKind.LibraryPick) is { } p
            ? Task.FromResult(BotDecisionCodec.DecodeLibraryPick(p, candidates))
            : _continuation!.ChooseLibraryPickAsync(ctx, candidates, kindLabel, optional, ct);

    public Task<bool> ChooseYesNoAsync(
        GameContext? ctx, string question, string? sourceCardName, CancellationToken ct = default)
        => Next(BotDecisionKind.YesNo) is { } p
            ? Task.FromResult(BotDecisionCodec.DecodeYesNo(p))
            : _continuation!.ChooseYesNoAsync(ctx, question, sourceCardName, ct);

    public Task<bool> ChooseToPayAsync(
        GameContext? ctx, PaymentOffer offer, CancellationToken ct = default)
        => Next(BotDecisionKind.YesNo) is { } p
            ? Task.FromResult(BotDecisionCodec.DecodeYesNo(p))
            : _continuation!.ChooseToPayAsync(ctx, offer, ct);

    public Task<IReadOnlyList<object>> ChooseAsync(
        GameContext ctx, ChoiceRequest req, CancellationToken ct = default)
        => Next(BotDecisionKind.Choose) is { } p
            ? Task.FromResult(BotDecisionCodec.DecodeChoose(p, req, ctx))
            : _continuation!.ChooseAsync(ctx, req, ct);

    // #4610: IPlayerAgent has no default implementations. ScriptedPlayerAgent answers these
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

    public Task<int> ChooseModeAmongAsync(GameContext ctx, IReadOnlyList<string> modes, IReadOnlyList<string?> unavailableReasons, IReadOnlyList<BotIntent>? modeIntents = null, CancellationToken ct = default) =>
        BaselineAnswers.ChooseModeAmongAsync(this, ctx, modes, unavailableReasons, modeIntents, ct);

    public Task<IReadOnlyList<int>> ChooseModesAmongAsync(GameContext ctx, IReadOnlyList<string> modes, int minModes, int maxModes, IReadOnlyList<string?> unavailableReasons, IReadOnlyList<BotIntent>? modeIntents = null, CancellationToken ct = default) =>
        BaselineAnswers.ChooseModesAmongAsync(this, ctx, modes, minModes, maxModes, unavailableReasons, modeIntents, ct);

    public Task<IReadOnlyList<int>> ChooseModesAsync(GameContext ctx, IReadOnlyList<string> modes, int minModes, int maxModes, IReadOnlyList<BotIntent>? modeIntents = null, CancellationToken ct = default) =>
        BaselineAnswers.ChooseModesAsync(this, ctx, modes, minModes, maxModes, modeIntents, ct);

    public Task<bool> ChooseExploreKeepOnTopAsync(GameContext? ctx, ICard exploringCreature, ICard revealedCard, CancellationToken ct = default) =>
        BaselineAnswers.ChooseExploreKeepOnTopAsync(this, ctx, exploringCreature, revealedCard, ct);

    public Task<bool> ChooseClashTopOrBottomAsync(GameContext? ctx, ICard revealedCard, CancellationToken ct = default) =>
        BaselineAnswers.ChooseClashTopOrBottomAsync(this, ctx, revealedCard, ct);

    public Task<bool> ChooseYesNoAsync(string question, BotIntent intent, CancellationToken ct = default) =>
        BaselineAnswers.ChooseYesNoAsync(this, question, intent, ct);

    public Task<bool> ChooseOptionalAsync(string question, BotIntent intent, string? sourceCardName, CancellationToken ct = default) =>
        BaselineAnswers.ChooseOptionalAsync(this, question, intent, sourceCardName, ct);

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
