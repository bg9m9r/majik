using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Decisions;
using Majik.Core.Game;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;

namespace Majik.TestSupport;

/// <summary>
/// The base of a test's own agent: a seat that answers the prompts the test
/// writes and, for every other prompt, what <see cref="IPlayerAgent"/> used
/// to answer by itself (<see cref="BaselineAnswers"/>, #4610). The interface
/// has no default implementations; a test agent names this base instead of
/// writing every prompt out.
///
/// <para>Write <c>class MyAgent : StubAgent, IPlayerAgent</c> and declare the
/// prompts the test cares about as public methods: naming the interface again
/// makes those the agent's answers, and every prompt not declared stays with
/// this base. A prompt the interface never answered by itself (priority, the
/// mulligan, targets, X, a mode, trigger order, mana, combat, scry, surveil)
/// throws here until the test declares it, so a test cannot be answered by
/// accident on those.</para>
///
/// <para>For tests only. A seat a player meets (a bot, a remote seat)
/// implements every prompt itself.</para>
/// </summary>
public abstract class StubAgent : IPlayerAgent
{
    private NotSupportedException NotAnswered(string prompt) =>
        new($"{GetType().Name} does not answer {prompt}: declare it on the agent.");

    SeatKind IPlayerAgent.Kind => SeatKind.Bot;

    bool IPlayerAgent.WantsSynthesizedTargetCandidates => false;

    bool IPlayerAgent.RepromptsAfterReversal => false;

    void IPlayerAgent.NotifyActionReversed(string reason) { }

    Task<PriorityAction> IPlayerAgent.ChoosePriorityActionAsync(GameContext ctx, CancellationToken ct) =>
        throw NotAnswered(nameof(IPlayerAgent.ChoosePriorityActionAsync));

    Task<MulliganDecision> IPlayerAgent.ChooseMulliganAsync(GameContext ctx, IReadOnlyList<ICard> hand, int mulligansTaken, CancellationToken ct) =>
        throw NotAnswered(nameof(IPlayerAgent.ChooseMulliganAsync));

    Task<IReadOnlyList<ICard>> IPlayerAgent.ChooseCardsToBottomAsync(GameContext ctx, IReadOnlyList<ICard> hand, int countToBottom, CancellationToken ct) =>
        throw NotAnswered(nameof(IPlayerAgent.ChooseCardsToBottomAsync));

    Task<IReadOnlyList<object>> IPlayerAgent.ChooseTargetsAsync(GameContext ctx, TargetRequest request, CancellationToken ct) =>
        throw NotAnswered(nameof(IPlayerAgent.ChooseTargetsAsync));

    Task<IReadOnlyList<object>> IPlayerAgent.ChooseAsync(GameContext ctx, ChoiceRequest req, CancellationToken ct) =>
        BaselineAnswers.ChooseAsync(this, ctx, req, ct);

    Task<Player?> IPlayerAgent.ChoosePlayerAsync(GameContext? ctx, IReadOnlyList<Player> candidates, string label, BotIntent intent, CancellationToken ct) =>
        BaselineAnswers.ChoosePlayerAsync(this, ctx, candidates, label, intent, ct);

    Task<int> IPlayerAgent.ChooseXAsync(GameContext ctx, ICard source, CancellationToken ct) =>
        throw NotAnswered(nameof(IPlayerAgent.ChooseXAsync));

    Task<IReadOnlyList<int>> IPlayerAgent.ChooseDamageDivisionAsync(GameContext? ctx, ICard source, int totalDamage, IReadOnlyList<object> targets, CancellationToken ct) =>
        BaselineAnswers.ChooseDamageDivisionAsync(this, ctx, source, totalDamage, targets, ct);

    Task<IReadOnlyList<int>> IPlayerAgent.ChooseCombatDamageAssignmentAsync(GameContext? ctx, Majik.Core.Combat.CombatDamageChoice choice, CancellationToken ct) =>
        BaselineAnswers.ChooseCombatDamageAssignmentAsync(this, ctx, choice, ct);

    Task<ManaColor> IPlayerAgent.ChooseColorAsync(GameContext? ctx, string sourceLabel, ManaColor fallback, CancellationToken ct) =>
        BaselineAnswers.ChooseColorAsync(this, ctx, sourceLabel, fallback, ct);

    Task<ICard?> IPlayerAgent.ChooseRevealCardFromHandAsync(GameContext? ctx, IReadOnlyList<ICard> matching, string matchLabel, CancellationToken ct) =>
        BaselineAnswers.ChooseRevealCardFromHandAsync(this, ctx, matching, matchLabel, ct);

    Task<string> IPlayerAgent.ChooseCardNameAsync(GameContext? ctx, CardNameRequest request, CancellationToken ct) =>
        BaselineAnswers.ChooseCardNameAsync(this, ctx, request, ct);

    Task<string> IPlayerAgent.ChooseCardNameAsync(GameContext? ctx, IReadOnlyList<string> suggested, string constraintLabel, string fallback, CancellationToken ct) =>
        BaselineAnswers.ChooseCardNameAsync(this, ctx, suggested, constraintLabel, fallback, ct);

    Task<int> IPlayerAgent.ChooseReplacementOrderAsync(GameContext ctx, IReadOnlyList<string> orders, CancellationToken ct) =>
        BaselineAnswers.ChooseReplacementOrderAsync(this, ctx, orders, ct);

    Task<int> IPlayerAgent.ChooseModeAsync(GameContext ctx, IReadOnlyList<string> modes, IReadOnlyList<BotIntent>? modeIntents, CancellationToken ct) =>
        throw NotAnswered(nameof(IPlayerAgent.ChooseModeAsync));

    Task<int> IPlayerAgent.ChooseModeAmongAsync(GameContext ctx, IReadOnlyList<string> modes, IReadOnlyList<string?> unavailableReasons, IReadOnlyList<BotIntent>? modeIntents, CancellationToken ct) =>
        BaselineAnswers.ChooseModeAmongAsync(this, ctx, modes, unavailableReasons, modeIntents, ct);

    Task<IReadOnlyList<int>> IPlayerAgent.ChooseModesAmongAsync(GameContext ctx, IReadOnlyList<string> modes, int minModes, int maxModes, IReadOnlyList<string?> unavailableReasons, IReadOnlyList<BotIntent>? modeIntents, CancellationToken ct) =>
        BaselineAnswers.ChooseModesAmongAsync(this, ctx, modes, minModes, maxModes, unavailableReasons, modeIntents, ct);

    Task<IReadOnlyList<int>> IPlayerAgent.ChooseModesAsync(GameContext ctx, IReadOnlyList<string> modes, int minModes, int maxModes, IReadOnlyList<BotIntent>? modeIntents, CancellationToken ct) =>
        BaselineAnswers.ChooseModesAsync(this, ctx, modes, minModes, maxModes, modeIntents, ct);

    Task<IReadOnlyList<ITriggeredAbility>> IPlayerAgent.OrderTriggersAsync(GameContext ctx, IReadOnlyList<ITriggeredAbility> mine, CancellationToken ct) =>
        throw NotAnswered(nameof(IPlayerAgent.OrderTriggersAsync));

    Task<ManaPayment> IPlayerAgent.ChooseManaSourcesAsync(GameContext ctx, ManaCost cost, CancellationToken ct) =>
        throw NotAnswered(nameof(IPlayerAgent.ChooseManaSourcesAsync));

    Task<ManaPayment> IPlayerAgent.ChooseManaSourcesForAsync(GameContext ctx, ManaCost cost, ManaPaymentSubject subject, CancellationToken ct) =>
        BaselineAnswers.ChooseManaSourcesForAsync(this, ctx, cost, subject, ct);

    Task<CombatPlan> IPlayerAgent.DeclareAttackersAsync(GameContext ctx, IReadOnlyList<Permanent> eligibleAttackers, CancellationToken ct) =>
        throw NotAnswered(nameof(IPlayerAgent.DeclareAttackersAsync));

    Task<BlockPlan> IPlayerAgent.DeclareBlockersAsync(GameContext ctx, IReadOnlyList<Permanent> attackers, IReadOnlyList<Permanent> eligibleBlockers, CancellationToken ct) =>
        throw NotAnswered(nameof(IPlayerAgent.DeclareBlockersAsync));

    Task<ScryAction.ScryDecision> IPlayerAgent.ChooseScryDecisionAsync(GameContext? ctx, IReadOnlyList<ICard> peeked, CancellationToken ct) =>
        throw NotAnswered(nameof(IPlayerAgent.ChooseScryDecisionAsync));

    Task<SurveilAction.SurveilDecision> IPlayerAgent.ChooseSurveilDecisionAsync(GameContext? ctx, IReadOnlyList<ICard> peeked, CancellationToken ct) =>
        throw NotAnswered(nameof(IPlayerAgent.ChooseSurveilDecisionAsync));

    Task<bool> IPlayerAgent.ChooseExploreKeepOnTopAsync(GameContext? ctx, ICard exploringCreature, ICard revealedCard, CancellationToken ct) =>
        BaselineAnswers.ChooseExploreKeepOnTopAsync(this, ctx, exploringCreature, revealedCard, ct);

    Task<bool> IPlayerAgent.ChooseClashTopOrBottomAsync(GameContext? ctx, ICard revealedCard, CancellationToken ct) =>
        BaselineAnswers.ChooseClashTopOrBottomAsync(this, ctx, revealedCard, ct);

    Task<ICard?> IPlayerAgent.ChooseLibraryPickAsync(GameContext? ctx, IReadOnlyList<ICard> candidates, string kindLabel, CancellationToken ct) =>
        BaselineAnswers.ChooseLibraryPickAsync(this, ctx, candidates, kindLabel, ct);

    Task<bool> IPlayerAgent.ChooseYesNoAsync(GameContext? ctx, string question, string? sourceCardName, CancellationToken ct) =>
        BaselineAnswers.ChooseYesNoAsync(this, ctx, question, sourceCardName, ct);

    Task<bool> IPlayerAgent.ChooseYesNoAsync(string question, BotIntent intent, CancellationToken ct) =>
        BaselineAnswers.ChooseYesNoAsync(this, question, intent, ct);

    Task<bool> IPlayerAgent.ChooseOptionalAsync(string question, BotIntent intent, string? sourceCardName, CancellationToken ct) =>
        BaselineAnswers.ChooseOptionalAsync(this, question, intent, sourceCardName, ct);

    Task<bool> IPlayerAgent.ChooseToPayAsync(GameContext? ctx, PaymentOffer offer, CancellationToken ct) =>
        BaselineAnswers.ChooseToPayAsync(this, ctx, offer, ct);

    Task<ICard?> IPlayerAgent.ChooseFromHandAsync(Player chooser, IReadOnlyList<ICard> candidates, BotIntent intent, CancellationToken ct) =>
        BaselineAnswers.ChooseFromHandAsync(this, chooser, candidates, intent, ct);

    Task<IReadOnlyList<ICard>> IPlayerAgent.ChooseAndOrderFromHandAsync(Player chooser, IReadOnlyList<ICard> candidates, int count, BotIntent intent, CancellationToken ct) =>
        BaselineAnswers.ChooseAndOrderFromHandAsync(this, chooser, candidates, count, intent, ct);

    Task<ICard?> IPlayerAgent.ChooseFromBattlefieldAsync(Player chooser, IReadOnlyList<ICard> candidates, BotIntent intent, CancellationToken ct) =>
        BaselineAnswers.ChooseFromBattlefieldAsync(this, chooser, candidates, intent, ct);

    Task<IReadOnlyList<ICard>> IPlayerAgent.ChooseSubsetToSacrificeAsync(GameContext? ctx, IReadOnlyList<ICard> candidates, int minCount, int maxCount, BotIntent intent, CancellationToken ct) =>
        BaselineAnswers.ChooseSubsetToSacrificeAsync(this, ctx, candidates, minCount, maxCount, intent, ct);

    Task<(IReadOnlyList<ICard> PileOne, IReadOnlyList<ICard> PileTwo)> IPlayerAgent.SplitIntoPilesAsync(GameContext? ctx, IReadOnlyList<ICard> objects, BotIntent intent, CancellationToken ct) =>
        BaselineAnswers.SplitIntoPilesAsync(this, ctx, objects, intent, ct);

    Task<int> IPlayerAgent.ChoosePileAsync(GameContext? ctx, IReadOnlyList<ICard> pileOne, IReadOnlyList<ICard> pileTwo, string label, BotIntent intent, CancellationToken ct) =>
        BaselineAnswers.ChoosePileAsync(this, ctx, pileOne, pileTwo, label, intent, ct);

    Task<ICard?> IPlayerAgent.ChooseFromPileAsync(Player chooser, IReadOnlyList<ICard> candidates, string pileLabel, BotIntent intent, CancellationToken ct) =>
        BaselineAnswers.ChooseFromPileAsync(this, chooser, candidates, pileLabel, intent, ct);

    Task<ICard?> IPlayerAgent.ChooseOptionalFromPileAsync(Player chooser, IReadOnlyList<ICard> candidates, string pileLabel, BotIntent intent, CancellationToken ct) =>
        BaselineAnswers.ChooseOptionalFromPileAsync(this, chooser, candidates, pileLabel, intent, ct);

    Task<ICard?> IPlayerAgent.ChooseFromRevealedAsync(GameContext? ctx, IReadOnlyList<ICard> revealed, IReadOnlyList<ICard> eligible, bool optional, string label, CancellationToken ct) =>
        BaselineAnswers.ChooseFromRevealedAsync(this, ctx, revealed, eligible, optional, label, ct);
}
