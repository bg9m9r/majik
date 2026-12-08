using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Game;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;

namespace Majik.Core.Decisions;

/// <summary>
/// An <see cref="IPlayerAgent"/> whose every prompt is asked through a game's
/// <see cref="DecisionChannel"/>: each prompt method builds the decision record
/// for its question and asks the channel, which puts it to the agent behind
/// this one. Code that still calls <c>agent.ChooseXxxAsync(...)</c> is given
/// one of these in place of the agent (<see cref="DecisionChannel.Through"/>),
/// so its questions pass through the channel without the call site changing;
/// steps 8.3 and 8.4 then change the call sites to ask the channel themselves.
///
/// <para>Nothing is decided here. Every prompt method of the interface is
/// implemented, none is left to an interface default (a default would answer
/// here instead of reaching the agent), and each decision carries the method
/// it came through (<see cref="Decision.Via"/>), so the agent behind is called
/// with the same method and the same arguments as before
/// (<c>ChannelAgentTests</c> holds both for every method of the interface).</para>
/// </summary>
internal sealed class ChannelAgent : IPlayerAgent
{
    private static readonly IReadOnlyList<ManaColor> FiveColors =
        [ManaColor.White, ManaColor.Blue, ManaColor.Black, ManaColor.Red, ManaColor.Green];

    private static readonly IReadOnlyList<string> TwoPileNames = ["The first pile", "The second pile"];

    private readonly IDecider _decider;

    internal ChannelAgent(DecisionChannel channel, Player seat, IPlayerAgent agent)
    {
        Channel = channel;
        Seat = seat;
        Agent = agent;
        _decider = channel.DeciderOf(agent);
    }

    /// <summary>The channel the prompts are asked through.</summary>
    public DecisionChannel Channel { get; }

    /// <summary>The player this agent answers for: who each decision is for.</summary>
    public Player Seat { get; }

    /// <summary>The agent that answers.</summary>
    public IPlayerAgent Agent { get; }

    // What is not a question goes straight to the agent.
    public SeatKind Kind => Agent.Kind;

    public bool WantsSynthesizedTargetCandidates => Agent.WantsSynthesizedTargetCandidates;

    public bool RepromptsAfterReversal => Agent.RepromptsAfterReversal;

    public void NotifyActionReversed(string reason) => Agent.NotifyActionReversed(reason);

    private Task<TAnswer> Ask<TAnswer>(Decision<TAnswer> decision, CancellationToken ct) =>
        Channel.AskOf(_decider, Agent.Kind, decision, ct);

    private static DecisionContext Cx(
        DecisionReason reason,
        GameContext? view = null,
        string prompt = "",
        BotIntent intent = BotIntent.None,
        ICard? source = null,
        Player? chooser = null) =>
        new(reason, prompt) { View = view, Intent = intent, Source = source, Chooser = chooser };

    public Task<PriorityAction> ChoosePriorityActionAsync(GameContext ctx, CancellationToken ct = default) =>
        Ask(new ChoosePriorityAction(Seat, Cx(DecisionReason.Priority, ctx))
        {
            Via = PromptMethod.ChoosePriorityAction,
        }, ct);

    public Task<MulliganDecision> ChooseMulliganAsync(
        GameContext ctx, IReadOnlyList<ICard> hand, int mulligansTaken, CancellationToken ct = default) =>
        Ask(new ChooseMulligan(Seat, Cx(DecisionReason.Mulligan, ctx), hand, mulligansTaken)
        {
            Via = PromptMethod.ChooseMulligan,
        }, ct);

    public Task<IReadOnlyList<ICard>> ChooseCardsToBottomAsync(
        GameContext ctx, IReadOnlyList<ICard> hand, int countToBottom, CancellationToken ct = default) =>
        Ask(new ChooseSome<ICard>(Seat, Cx(DecisionReason.MulliganBottom, ctx), hand, countToBottom, countToBottom)
        {
            Via = PromptMethod.ChooseCardsToBottom,
        }, ct);

    public Task<IReadOnlyList<object>> ChooseTargetsAsync(
        GameContext ctx, TargetRequest request, CancellationToken ct = default) =>
        Ask(new ChooseTargets(
            Seat,
            Cx(DecisionReason.Targets, ctx, request?.Description ?? "", request?.Intent ?? BotIntent.None),
            request!)
        {
            Via = PromptMethod.ChooseTargets,
            MayBackOut = ctx?.IsAnnouncing(Seat) == true,
        }, ct);

    public Task<IReadOnlyList<object>> ChooseAsync(GameContext ctx, ChoiceRequest req, CancellationToken ct = default) =>
        Ask(new DeclarativeChoice(
            Seat,
            Cx(DecisionReason.Declarative, ctx, req?.Description ?? "", req?.Intent ?? BotIntent.None),
            req!)
        {
            Via = PromptMethod.Choose,
        }, ct);

    public Task<Player?> ChoosePlayerAsync(
        GameContext? ctx,
        IReadOnlyList<Player> candidates,
        string label,
        BotIntent intent = BotIntent.None,
        CancellationToken ct = default) =>
        Ask(new ChooseOne<Player>(Seat, Cx(DecisionReason.Player, ctx, label, intent), candidates)
        {
            Via = PromptMethod.ChoosePlayer,
        }, ct);

    public Task<int> ChooseXAsync(GameContext ctx, ICard source, CancellationToken ct = default) =>
        Ask(new ChooseNumber(Seat, Cx(DecisionReason.X, ctx, source: source))
        {
            Via = PromptMethod.ChooseX,
        }, ct);

    public Task<IReadOnlyList<int>> ChooseDamageDivisionAsync(
        GameContext? ctx,
        ICard source,
        int totalDamage,
        IReadOnlyList<object> targets,
        CancellationToken ct = default) =>
        Ask(new Distribute(Seat, Cx(DecisionReason.DivideDamage, ctx, source: source), totalDamage, targets)
        {
            Via = PromptMethod.ChooseDamageDivision,
        }, ct);

    public Task<IReadOnlyList<int>> ChooseCombatDamageAssignmentAsync(
        GameContext? ctx, CombatDamageChoice choice, CancellationToken ct = default) =>
        Ask(new Distribute(
            Seat,
            Cx(DecisionReason.CombatDamage, ctx, source: choice?.Source),
            choice?.Total ?? 0,
            choice?.Recipients.Select(r => r.Target).ToList() ?? [])
        {
            Combat = choice,
            Via = PromptMethod.ChooseCombatDamageAssignment,
        }, ct);

    public Task<ManaColor> ChooseColorAsync(
        GameContext? ctx,
        string sourceLabel,
        ManaColor fallback = ManaColor.White,
        CancellationToken ct = default) =>
        Ask(new ChooseOne<ManaColor>(Seat, Cx(DecisionReason.Color, ctx, sourceLabel, BotIntent.Ramp), FiveColors)
        {
            Suggested = fallback,
            Via = PromptMethod.ChooseColor,
        }, ct);

    public Task<ICard?> ChooseRevealCardFromHandAsync(
        GameContext? ctx, IReadOnlyList<ICard> matching, string matchLabel, CancellationToken ct = default) =>
        Ask(new ChooseOne<ICard>(Seat, Cx(DecisionReason.RevealFromHand, ctx, matchLabel), matching, Optional: true)
        {
            Via = PromptMethod.ChooseRevealCardFromHand,
        }, ct);

    public Task<string> ChooseCardNameAsync(GameContext? ctx, CardNameRequest request, CancellationToken ct = default) =>
        Ask(new ChooseName(
            Seat,
            Cx(DecisionReason.CardName, ctx, request?.Label ?? "") with { SourceName = request?.SourceCardName },
            request?.Suggested!,
            request?.NonlandOnly ?? false)
        {
            Via = PromptMethod.ChooseCardNameByRequest,
        }, ct);

    public Task<string> ChooseCardNameAsync(
        GameContext? ctx,
        IReadOnlyList<string> suggested,
        string constraintLabel,
        string fallback = "",
        CancellationToken ct = default) =>
        Ask(new ChooseName(Seat, Cx(DecisionReason.CardName, ctx, constraintLabel), suggested)
        {
            Default = fallback,
            Via = PromptMethod.ChooseCardNameAmongSuggested,
        }, ct);

    public Task<int> ChooseReplacementOrderAsync(
        GameContext ctx, IReadOnlyList<string> orders, CancellationToken ct = default) =>
        First(Ask(new ChooseOption(Seat, Cx(DecisionReason.ReplacementOrder, ctx), orders)
        {
            Via = PromptMethod.ChooseReplacementOrder,
        }, ct));

    public Task<int> ChooseModeAsync(
        GameContext ctx,
        IReadOnlyList<string> modes,
        IReadOnlyList<BotIntent>? modeIntents = null,
        CancellationToken ct = default) =>
        First(Ask(new ChooseOption(Seat, Cx(DecisionReason.Modes, ctx), modes)
        {
            Intents = modeIntents,
            Via = PromptMethod.ChooseMode,
        }, ct));

    public Task<int> ChooseModeAmongAsync(
        GameContext ctx,
        IReadOnlyList<string> modes,
        IReadOnlyList<string?> unavailableReasons,
        IReadOnlyList<BotIntent>? modeIntents = null,
        CancellationToken ct = default) =>
        First(Ask(new ChooseOption(Seat, Cx(DecisionReason.Modes, ctx), modes)
        {
            Unavailable = unavailableReasons,
            Intents = modeIntents,
            Via = PromptMethod.ChooseModeAmong,
        }, ct));

    public Task<IReadOnlyList<int>> ChooseModesAmongAsync(
        GameContext ctx,
        IReadOnlyList<string> modes,
        int minModes,
        int maxModes,
        IReadOnlyList<string?> unavailableReasons,
        IReadOnlyList<BotIntent>? modeIntents = null,
        CancellationToken ct = default) =>
        Ask(new ChooseOption(Seat, Cx(DecisionReason.Modes, ctx), modes, minModes, maxModes)
        {
            Unavailable = unavailableReasons,
            Intents = modeIntents,
            Via = PromptMethod.ChooseModesAmong,
        }, ct);

    public Task<IReadOnlyList<int>> ChooseModesAsync(
        GameContext ctx,
        IReadOnlyList<string> modes,
        int minModes,
        int maxModes,
        IReadOnlyList<BotIntent>? modeIntents = null,
        CancellationToken ct = default) =>
        Ask(new ChooseOption(Seat, Cx(DecisionReason.Modes, ctx), modes, minModes, maxModes)
        {
            Intents = modeIntents,
            Via = PromptMethod.ChooseModes,
        }, ct);

    public Task<IReadOnlyList<ITriggeredAbility>> OrderTriggersAsync(
        GameContext ctx, IReadOnlyList<ITriggeredAbility> mine, CancellationToken ct = default) =>
        Ask(new ChooseOrder<ITriggeredAbility>(Seat, Cx(DecisionReason.TriggerOrder, ctx), mine)
        {
            Via = PromptMethod.OrderTriggers,
        }, ct);

    public Task<ManaPayment> ChooseManaSourcesAsync(GameContext ctx, ManaCost cost, CancellationToken ct = default) =>
        Ask(new Pay(Seat, Cx(DecisionReason.Mana, ctx), cost)
        {
            Via = PromptMethod.ChooseManaSources,
        }, ct);

    public Task<ManaPayment> ChooseManaSourcesForAsync(
        GameContext ctx, ManaCost cost, ManaPaymentSubject subject, CancellationToken ct = default) =>
        Ask(new Pay(Seat, Cx(DecisionReason.Mana, ctx, source: subject?.Source), cost, subject)
        {
            Via = PromptMethod.ChooseManaSourcesFor,
        }, ct);

    public Task<CombatPlan> DeclareAttackersAsync(
        GameContext ctx, IReadOnlyList<Permanent> eligibleAttackers, CancellationToken ct = default) =>
        Ask(new DeclareAttackers(Seat, Cx(DecisionReason.Attackers, ctx), eligibleAttackers)
        {
            Via = PromptMethod.DeclareAttackers,
        }, ct);

    public Task<BlockPlan> DeclareBlockersAsync(
        GameContext ctx,
        IReadOnlyList<Permanent> attackers,
        IReadOnlyList<Permanent> eligibleBlockers,
        CancellationToken ct = default) =>
        Ask(new DeclareBlockers(Seat, Cx(DecisionReason.Blockers, ctx), attackers, eligibleBlockers)
        {
            Via = PromptMethod.DeclareBlockers,
        }, ct);

    public async Task<ScryAction.ScryDecision> ChooseScryDecisionAsync(
        GameContext? ctx, IReadOnlyList<ICard> peeked, CancellationToken ct = default)
    {
        var separated = await Ask(new Separate(Seat, Cx(DecisionReason.Scry, ctx), peeked)
        {
            Via = PromptMethod.ChooseScryDecision,
        }, ct).ConfigureAwait(false);
        return separated is null ? null! : new ScryAction.ScryDecision(ToBottom: separated.Rest, TopOrder: separated.Kept);
    }

    public async Task<SurveilAction.SurveilDecision> ChooseSurveilDecisionAsync(
        GameContext? ctx, IReadOnlyList<ICard> peeked, CancellationToken ct = default)
    {
        var separated = await Ask(new Separate(Seat, Cx(DecisionReason.Surveil, ctx), peeked)
        {
            Via = PromptMethod.ChooseSurveilDecision,
        }, ct).ConfigureAwait(false);
        return separated is null
            ? null!
            : new SurveilAction.SurveilDecision(ToGraveyard: separated.Rest, TopOrder: separated.Kept);
    }

    public Task<bool> ChooseExploreKeepOnTopAsync(
        GameContext? ctx, ICard exploringCreature, ICard revealedCard, CancellationToken ct = default) =>
        Ask(new YesNo(
            Seat,
            Cx(DecisionReason.Explore, ctx, KeepOnTop(revealedCard, ""), source: exploringCreature))
        {
            Card = revealedCard,
            Via = PromptMethod.ChooseExploreKeepOnTop,
        }, ct);

    public Task<bool> ChooseClashTopOrBottomAsync(GameContext? ctx, ICard revealedCard, CancellationToken ct = default) =>
        Ask(new YesNo(Seat, Cx(DecisionReason.Clash, ctx, KeepOnTop(revealedCard, " (clash)")))
        {
            Card = revealedCard,
            Via = PromptMethod.ChooseClashTopOrBottom,
        }, ct);

    private static string KeepOnTop(ICard? revealed, string suffix) =>
        revealed?.Name is { Length: > 0 } name
            ? $"Keep {name} on top of your library?{suffix}"
            : $"Keep the revealed card on top of your library?{suffix}";

    public Task<ICard?> ChooseLibraryPickAsync(
        GameContext? ctx, IReadOnlyList<ICard> candidates, string kindLabel, CancellationToken ct = default) =>
        // A search may find nothing.
        Ask(new ChooseOne<ICard>(
            Seat, Cx(DecisionReason.LibrarySearch, ctx, kindLabel, BotIntent.Tutor), candidates, Optional: true)
        {
            Via = PromptMethod.ChooseLibraryPick,
        }, ct);

    public Task<bool> ChooseYesNoAsync(
        GameContext? ctx, string question, string? sourceCardName, CancellationToken ct = default) =>
        Ask(new YesNo(Seat, Cx(DecisionReason.May, ctx, question) with { SourceName = sourceCardName })
        {
            Via = PromptMethod.ChooseYesNoNamed,
        }, ct);

    public Task<bool> ChooseYesNoAsync(string question, BotIntent intent, CancellationToken ct = default) =>
        Ask(new YesNo(Seat, Cx(DecisionReason.May, prompt: question, intent: intent))
        {
            Via = PromptMethod.ChooseYesNoByIntent,
        }, ct);

    public Task<bool> ChooseOptionalAsync(
        string question, BotIntent intent, string? sourceCardName, CancellationToken ct = default) =>
        Ask(new YesNo(Seat, Cx(DecisionReason.May, prompt: question, intent: intent) with { SourceName = sourceCardName })
        {
            Via = PromptMethod.ChooseOptional,
        }, ct);

    public Task<bool> ChooseToPayAsync(GameContext? ctx, PaymentOffer offer, CancellationToken ct = default) =>
        Ask(new YesNo(
            Seat,
            Cx(DecisionReason.PayCost, ctx, offer?.Question ?? "", offer?.Intent ?? BotIntent.None, offer?.Source))
        {
            Offer = offer,
            Via = PromptMethod.ChooseToPay,
        }, ct);

    public Task<ICard?> ChooseFromHandAsync(
        Player chooser, IReadOnlyList<ICard> candidates, BotIntent intent, CancellationToken ct = default) =>
        Ask(new ChooseOne<ICard>(Seat, Cx(DecisionReason.FromHand, intent: intent, chooser: chooser), candidates)
        {
            Via = PromptMethod.ChooseFromHand,
        }, ct);

    public Task<IReadOnlyList<ICard>> ChooseAndOrderFromHandAsync(
        Player chooser,
        IReadOnlyList<ICard> candidates,
        int count,
        BotIntent intent,
        CancellationToken ct = default) =>
        Ask(new ChooseOrder<ICard>(
            Seat, Cx(DecisionReason.OrderFromHand, intent: intent, chooser: chooser), candidates, count)
        {
            Via = PromptMethod.ChooseAndOrderFromHand,
        }, ct);

    public Task<ICard?> ChooseFromBattlefieldAsync(
        Player chooser, IReadOnlyList<ICard> candidates, BotIntent intent, CancellationToken ct = default) =>
        Ask(new ChooseOne<ICard>(Seat, Cx(DecisionReason.FromBattlefield, intent: intent, chooser: chooser), candidates)
        {
            Via = PromptMethod.ChooseFromBattlefield,
        }, ct);

    public Task<IReadOnlyList<ICard>> ChooseSubsetToSacrificeAsync(
        GameContext? ctx,
        IReadOnlyList<ICard> candidates,
        int minCount,
        int maxCount,
        BotIntent intent = BotIntent.None,
        CancellationToken ct = default) =>
        Ask(new ChooseSome<ICard>(Seat, Cx(DecisionReason.Sacrifice, ctx, intent: intent), candidates, minCount, maxCount)
        {
            Via = PromptMethod.ChooseSubsetToSacrifice,
        }, ct);

    public async Task<(IReadOnlyList<ICard> PileOne, IReadOnlyList<ICard> PileTwo)> SplitIntoPilesAsync(
        GameContext? ctx, IReadOnlyList<ICard> objects, BotIntent intent = BotIntent.None, CancellationToken ct = default)
    {
        var separated = await Ask(new Separate(Seat, Cx(DecisionReason.Piles, ctx, intent: intent), objects)
        {
            Via = PromptMethod.SplitIntoPiles,
        }, ct).ConfigureAwait(false);
        return (separated.Kept, separated.Rest);
    }

    public Task<int> ChoosePileAsync(
        GameContext? ctx,
        IReadOnlyList<ICard> pileOne,
        IReadOnlyList<ICard> pileTwo,
        string label,
        BotIntent intent = BotIntent.None,
        CancellationToken ct = default) =>
        First(Ask(new ChooseOption(Seat, Cx(DecisionReason.Pile, ctx, label, intent), TwoPileNames)
        {
            Piles = new TwoPiles(pileOne, pileTwo),
            Via = PromptMethod.ChoosePile,
        }, ct));

    public Task<ICard?> ChooseFromPileAsync(
        Player chooser,
        IReadOnlyList<ICard> candidates,
        string pileLabel,
        BotIntent intent,
        CancellationToken ct = default) =>
        Ask(new ChooseOne<ICard>(
            Seat, Cx(DecisionReason.FromPile, prompt: pileLabel, intent: intent, chooser: chooser), candidates)
        {
            Via = PromptMethod.ChooseFromPile,
        }, ct);

    public Task<ICard?> ChooseOptionalFromPileAsync(
        Player chooser,
        IReadOnlyList<ICard> candidates,
        string pileLabel,
        BotIntent intent,
        CancellationToken ct = default) =>
        Ask(new ChooseOne<ICard>(
            Seat,
            Cx(DecisionReason.FromPile, prompt: pileLabel, intent: intent, chooser: chooser),
            candidates,
            Optional: true)
        {
            Via = PromptMethod.ChooseOptionalFromPile,
        }, ct);

    public Task<ICard?> ChooseFromRevealedAsync(
        GameContext? ctx,
        IReadOnlyList<ICard> revealed,
        IReadOnlyList<ICard> eligible,
        bool optional,
        string label,
        CancellationToken ct = default) =>
        Ask(new ChooseOne<ICard>(Seat, Cx(DecisionReason.FromRevealed, ctx, label), eligible, optional)
        {
            Shown = revealed,
            Via = PromptMethod.ChooseFromRevealed,
        }, ct);

    /// <summary>The one index a single-option prompt answers with.</summary>
    private static async Task<int> First(Task<IReadOnlyList<int>> chosen)
    {
        var indices = await chosen.ConfigureAwait(false);
        return indices is { Count: > 0 } ? indices[0] : 0;
    }
}
