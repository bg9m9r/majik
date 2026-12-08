using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;

namespace Majik.Core.Api.BotReplay;

/// <summary>
/// Decorator over the live bot agent that durably records every answer at the
/// <see cref="IPlayerAgent"/> boundary before returning it verbatim. Installed
/// ONLY by the server layer (<c>ServerGameFactory.InstallBotAgent</c>) when
/// <c>EnginePersistenceOptions.Enabled</c> — sandbox/sim agents never see it
/// by construction.
///
/// <para>It overrides exactly the 15 primitive decision methods
/// <c>BotPlayerAgent</c> overrides (see <c>CodecCoverageTripwireTests</c>);
/// the other prompt methods forward to <c>BaselineAnswers</c>, which asks
/// these primitives of <c>this</c>, so the whole prompt surface is covered.</para>
///
/// <para>The append is AWAITED before the answer is returned (ordering +
/// durability; the append is ~ms against 1500&#160;ms-class decisions). An
/// <see cref="UnsupportedBotDecisionException"/> from the encoder is a logged
/// degrade: the answer is returned unrecorded (the live game continues; a
/// later rehydrate stops gracefully at the gap) — never a corrupt record.</para>
/// </summary>
public sealed class RecordingPlayerAgent : IPlayerAgent
{
    private readonly IPlayerAgent _inner;
    private readonly Func<BotDecisionRecord, Task> _record;
    private readonly Action<UnsupportedBotDecisionException>? _onUnsupported;
    private int _botSeq;

    /// <param name="inner">The live bot agent every prompt is delegated to.</param>
    /// <param name="record">Durable append — awaited before each answer returns.</param>
    /// <param name="startSeq">First botSeq to stamp — 0 for a fresh match;
    /// <c>records.Count</c> when continuing after a rehydrated replay.</param>
    /// <param name="onUnsupported">Invoked when an answer cannot be encoded
    /// (exotic cost/candidate type). Null = rethrow (strict mode for tests);
    /// the server passes a logging callback so live play degrades instead.</param>
    public RecordingPlayerAgent(
        IPlayerAgent inner,
        Func<BotDecisionRecord, Task> record,
        int startSeq = 0,
        Action<UnsupportedBotDecisionException>? onUnsupported = null)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _record = record ?? throw new ArgumentNullException(nameof(record));
        _botSeq = startSeq;
        _onUnsupported = onUnsupported;
    }

    /// <summary>The wrapped live agent (used by tests / diagnostics).</summary>
    public IPlayerAgent Inner => _inner;

    private async Task<T> RecordAsync<T>(T answer, BotDecisionKind kind, Func<T, BotDecisionPayload> encode)
    {
        BotDecisionPayload payload;
        try
        {
            payload = encode(answer);
        }
        catch (UnsupportedBotDecisionException ex) when (_onUnsupported != null)
        {
            // Logged degrade: skip the record (botSeq does not advance), keep
            // the live game running. The decision stream ends usable up to
            // here; a later rehydrate stops gracefully at the gap.
            _onUnsupported(ex);
            return answer;
        }

        await _record(new BotDecisionRecord(_botSeq, kind, payload)).ConfigureAwait(false);
        _botSeq++;
        return answer;
    }

    public async Task<PriorityAction> ChoosePriorityActionAsync(GameContext ctx, CancellationToken ct = default)
        => await RecordAsync(
            await _inner.ChoosePriorityActionAsync(ctx, ct).ConfigureAwait(false),
            BotDecisionKind.Priority, BotDecisionCodec.EncodePriority).ConfigureAwait(false);

    public async Task<MulliganDecision> ChooseMulliganAsync(
        GameContext ctx, IReadOnlyList<ICard> hand, int mulligansTaken, CancellationToken ct = default)
        => await RecordAsync(
            await _inner.ChooseMulliganAsync(ctx, hand, mulligansTaken, ct).ConfigureAwait(false),
            BotDecisionKind.Mulligan, BotDecisionCodec.EncodeMulligan).ConfigureAwait(false);

    public async Task<IReadOnlyList<ICard>> ChooseCardsToBottomAsync(
        GameContext ctx, IReadOnlyList<ICard> hand, int countToBottom, CancellationToken ct = default)
        => await RecordAsync(
            await _inner.ChooseCardsToBottomAsync(ctx, hand, countToBottom, ct).ConfigureAwait(false),
            BotDecisionKind.CardsToBottom, BotDecisionCodec.EncodeCardsToBottom).ConfigureAwait(false);

    public async Task<IReadOnlyList<object>> ChooseTargetsAsync(
        GameContext ctx, TargetRequest request, CancellationToken ct = default)
        => await RecordAsync(
            await _inner.ChooseTargetsAsync(ctx, request, ct).ConfigureAwait(false),
            BotDecisionKind.Targets, BotDecisionCodec.EncodeTargets).ConfigureAwait(false);

    public async Task<int> ChooseXAsync(GameContext ctx, ICard source, CancellationToken ct = default)
        => await RecordAsync(
            await _inner.ChooseXAsync(ctx, source, ct).ConfigureAwait(false),
            BotDecisionKind.X, BotDecisionCodec.EncodeX).ConfigureAwait(false);

    public async Task<int> ChooseModeAsync(
        GameContext ctx,
        IReadOnlyList<string> modes,
        IReadOnlyList<BotIntent>? modeIntents = null,
        CancellationToken ct = default)
        => await RecordAsync(
            await _inner.ChooseModeAsync(ctx, modes, modeIntents, ct).ConfigureAwait(false),
            BotDecisionKind.Mode, BotDecisionCodec.EncodeMode).ConfigureAwait(false);

    public async Task<IReadOnlyList<ITriggeredAbility>> OrderTriggersAsync(
        GameContext ctx, IReadOnlyList<ITriggeredAbility> mine, CancellationToken ct = default)
        => await RecordAsync(
            await _inner.OrderTriggersAsync(ctx, mine, ct).ConfigureAwait(false),
            BotDecisionKind.TriggerOrder, BotDecisionCodec.EncodeTriggerOrder).ConfigureAwait(false);

    public async Task<ManaPayment> ChooseManaSourcesAsync(
        GameContext ctx, ManaCost cost, CancellationToken ct = default)
        => await RecordAsync(
            await _inner.ChooseManaSourcesAsync(ctx, cost, ct).ConfigureAwait(false),
            BotDecisionKind.ManaSources, BotDecisionCodec.EncodeManaSources).ConfigureAwait(false);

    // #4249 — the subject carries the spend context the payment uses.
    public async Task<ManaPayment> ChooseManaSourcesForAsync(
        GameContext ctx, ManaCost cost, ManaPaymentSubject subject, CancellationToken ct = default)
        => await RecordAsync(
            await _inner.ChooseManaSourcesForAsync(ctx, cost, subject, ct).ConfigureAwait(false),
            BotDecisionKind.ManaSources, BotDecisionCodec.EncodeManaSources).ConfigureAwait(false);

    public async Task<CombatPlan> DeclareAttackersAsync(
        GameContext ctx, IReadOnlyList<Permanent> eligibleAttackers, CancellationToken ct = default)
        => await RecordAsync(
            await _inner.DeclareAttackersAsync(ctx, eligibleAttackers, ct).ConfigureAwait(false),
            BotDecisionKind.Attackers, BotDecisionCodec.EncodeAttackers).ConfigureAwait(false);

    public async Task<BlockPlan> DeclareBlockersAsync(
        GameContext ctx, IReadOnlyList<Permanent> attackers, IReadOnlyList<Permanent> eligibleBlockers,
        CancellationToken ct = default)
        => await RecordAsync(
            await _inner.DeclareBlockersAsync(ctx, attackers, eligibleBlockers, ct).ConfigureAwait(false),
            BotDecisionKind.Blockers, BotDecisionCodec.EncodeBlockers).ConfigureAwait(false);

    public async Task<ScryAction.ScryDecision> ChooseScryDecisionAsync(
        GameContext? ctx, IReadOnlyList<ICard> peeked, CancellationToken ct = default)
        => await RecordAsync(
            await _inner.ChooseScryDecisionAsync(ctx, peeked, ct).ConfigureAwait(false),
            BotDecisionKind.Scry, BotDecisionCodec.EncodeScry).ConfigureAwait(false);

    public async Task<SurveilAction.SurveilDecision> ChooseSurveilDecisionAsync(
        GameContext? ctx, IReadOnlyList<ICard> peeked, CancellationToken ct = default)
        => await RecordAsync(
            await _inner.ChooseSurveilDecisionAsync(ctx, peeked, ct).ConfigureAwait(false),
            BotDecisionKind.Surveil, BotDecisionCodec.EncodeSurveil).ConfigureAwait(false);

    public async Task<ICard?> ChooseLibraryPickAsync(
        GameContext? ctx, IReadOnlyList<ICard> candidates, string kindLabel, CancellationToken ct = default)
        => await RecordAsync(
            await _inner.ChooseLibraryPickAsync(ctx, candidates, kindLabel, ct).ConfigureAwait(false),
            BotDecisionKind.LibraryPick, BotDecisionCodec.EncodeLibraryPick).ConfigureAwait(false);

    public async Task<bool> ChooseYesNoAsync(
        GameContext? ctx, string question, string? sourceCardName, CancellationToken ct = default)
        => await RecordAsync(
            await _inner.ChooseYesNoAsync(ctx, question, sourceCardName, ct).ConfigureAwait(false),
            BotDecisionKind.YesNo, BotDecisionCodec.EncodeYesNo).ConfigureAwait(false);

    public async Task<bool> ChooseToPayAsync(
        GameContext? ctx, PaymentOffer offer, CancellationToken ct = default)
        => await RecordAsync(
            await _inner.ChooseToPayAsync(ctx, offer, ct).ConfigureAwait(false),
            BotDecisionKind.YesNo, BotDecisionCodec.EncodeYesNo).ConfigureAwait(false);

    public async Task<IReadOnlyList<object>> ChooseAsync(
        GameContext ctx, ChoiceRequest req, CancellationToken ct = default)
        => await RecordAsync(
            await _inner.ChooseAsync(ctx, req, ct).ConfigureAwait(false),
            BotDecisionKind.Choose, BotDecisionCodec.EncodeChoose).ConfigureAwait(false);

    // #4610: IPlayerAgent has no default implementations. RecordingPlayerAgent answers these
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

    public Task<ICard?> ChooseFromHandAsync(Player chooser, IReadOnlyList<ICard> candidates, BotIntent intent, CancellationToken ct = default) =>
        BaselineAnswers.ChooseFromHandAsync(this, chooser, candidates, intent, ct);

    public Task<IReadOnlyList<ICard>> ChooseAndOrderFromHandAsync(Player chooser, IReadOnlyList<ICard> candidates, int count, BotIntent intent, CancellationToken ct = default) =>
        BaselineAnswers.ChooseAndOrderFromHandAsync(this, chooser, candidates, count, intent, ct);

    public Task<ICard?> ChooseFromBattlefieldAsync(Player chooser, IReadOnlyList<ICard> candidates, BotIntent intent, CancellationToken ct = default) =>
        BaselineAnswers.ChooseFromBattlefieldAsync(this, chooser, candidates, intent, ct);

    public Task<IReadOnlyList<ICard>> ChooseSubsetToSacrificeAsync(GameContext? ctx, IReadOnlyList<ICard> candidates, int minCount, int maxCount, BotIntent intent = BotIntent.None, CancellationToken ct = default) =>
        BaselineAnswers.ChooseSubsetToSacrificeAsync(this, ctx, candidates, minCount, maxCount, intent, ct);

    public Task<(IReadOnlyList<ICard> PileOne, IReadOnlyList<ICard> PileTwo)> SplitIntoPilesAsync(GameContext? ctx, IReadOnlyList<ICard> objects, BotIntent intent = BotIntent.None, CancellationToken ct = default) =>
        BaselineAnswers.SplitIntoPilesAsync(this, ctx, objects, intent, ct);

    public Task<int> ChoosePileAsync(GameContext? ctx, IReadOnlyList<ICard> pileOne, IReadOnlyList<ICard> pileTwo, string label, BotIntent intent = BotIntent.None, CancellationToken ct = default) =>
        BaselineAnswers.ChoosePileAsync(this, ctx, pileOne, pileTwo, label, intent, ct);

    public Task<ICard?> ChooseFromPileAsync(Player chooser, IReadOnlyList<ICard> candidates, string pileLabel, BotIntent intent, CancellationToken ct = default) =>
        BaselineAnswers.ChooseFromPileAsync(this, chooser, candidates, pileLabel, intent, ct);

    public Task<ICard?> ChooseOptionalFromPileAsync(Player chooser, IReadOnlyList<ICard> candidates, string pileLabel, BotIntent intent, CancellationToken ct = default) =>
        BaselineAnswers.ChooseOptionalFromPileAsync(this, chooser, candidates, pileLabel, intent, ct);

    public Task<ICard?> ChooseFromRevealedAsync(GameContext? ctx, IReadOnlyList<ICard> revealed, IReadOnlyList<ICard> eligible, bool optional, string label, CancellationToken ct = default) =>
        BaselineAnswers.ChooseFromRevealedAsync(this, ctx, revealed, eligible, optional, label, ct);

    public bool WantsSynthesizedTargetCandidates => false;

    public Majik.Core.Decisions.SeatKind Kind => _inner.Kind;

    public bool RepromptsAfterReversal => false;
}
