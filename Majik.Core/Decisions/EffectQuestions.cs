using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;

namespace Majik.Core.Decisions;

/// <summary>
/// The questions many effects ask in the same words, each as its decision
/// record: on the channel a caller names (card code names its context's,
/// <c>ResolutionContext.Decisions</c>), or to the agent an effect holds for the
/// asked player (<see cref="AgentDecisions.Of"/>). The channel judges the
/// answer; no caller checks it.
/// </summary>
internal static class EffectQuestions
{
    /// <summary>A "you may".</summary>
    public static Task<bool> MayAsync(
        IPlayerAgent agent, Player player, GameContext? view, string question, BotIntent intent,
        string? sourceName, CancellationToken ct) =>
        AgentDecisions.Of(agent).MayAsync(player, view, question, intent, sourceName, ct);

    // The same questions for card code, which asks through its context
    // (ResolutionContext.Decisions, #4613): no agent in hand.

    /// <summary>A "you may".</summary>
    public static Task<bool> MayAsync(
        this IDecisions decisions, Player player, GameContext? view, string question, BotIntent intent,
        string? sourceName, CancellationToken ct = default) =>
        decisions.Ask(
            new YesNo(player, new DecisionContext(DecisionReason.May, question)
            {
                View = view,
                Intent = intent,
                SourceName = sourceName,
            }),
            ct);

    /// <summary>CR 700.2 — one mode of <paramref name="modes"/>, by index.</summary>
    public static async Task<int> ModeAsync(
        this IDecisions decisions, Player player, GameContext? view, IReadOnlyList<string> modes,
        IReadOnlyList<BotIntent>? intents, CancellationToken ct = default)
    {
        var chosen = await decisions.Ask(
            new ChooseOption(player, new DecisionContext(DecisionReason.Modes) { View = view }, modes)
            {
                Intents = intents,
            },
            ct).ConfigureAwait(false);
        return chosen is { Count: > 0 } ? chosen[0] : 0;
    }

    /// <summary>The X of <paramref name="source"/>, from 0. No upper bound is
    /// put to the seat: the asking effect takes as much of the answer as can
    /// be paid.</summary>
    public static Task<int> XAsync(
        this IDecisions decisions, Player player, GameContext? view, ICard source, CancellationToken ct = default) =>
        decisions.Ask(
            new ChooseNumber(player, new DecisionContext(DecisionReason.X) { View = view, Source = source }), ct);

    /// <summary>A color of mana; <paramref name="suggested"/> where nobody says.</summary>
    public static Task<ManaColor> ManaColorAsync(
        this IDecisions decisions, Player player, GameContext? view, string label, ManaColor suggested,
        CancellationToken ct = default) =>
        decisions.Ask(
            new ChooseOne<ManaColor>(
                player,
                new DecisionContext(DecisionReason.Color, label) { View = view, Intent = BotIntent.Ramp },
                ChannelAgent.FiveColors)
            {
                Suggested = suggested,
            },
            ct);

    /// <summary>Cards separated into two piles.</summary>
    public static async Task<(IReadOnlyList<ICard> PileOne, IReadOnlyList<ICard> PileTwo)> TwoPilesAsync(
        this IDecisions decisions, Player player, GameContext? view, IReadOnlyList<ICard> objects, BotIntent intent,
        CancellationToken ct = default)
    {
        var separated = await decisions.Ask(
            new Separate(player, new DecisionContext(DecisionReason.Piles) { View = view, Intent = intent }, objects),
            ct).ConfigureAwait(false);
        return (separated.Kept, separated.Rest);
    }

    /// <summary>One of two piles: 0 or 1.</summary>
    public static async Task<int> PileAsync(
        this IDecisions decisions, Player player, GameContext? view, IReadOnlyList<ICard> pileOne,
        IReadOnlyList<ICard> pileTwo, string label, BotIntent intent, CancellationToken ct = default)
    {
        var chosen = await decisions.Ask(
            new ChooseOption(
                player,
                new DecisionContext(DecisionReason.Pile, label) { View = view, Intent = intent },
                ChannelAgent.TwoPileNames)
            {
                Piles = new TwoPiles(pileOne, pileTwo),
            },
            ct).ConfigureAwait(false);
        return chosen is { Count: > 0 } ? chosen[0] : 0;
    }

    /// <summary>CR 614.12 — a yes or no answered as a permanent enters, shown with the card.</summary>
    public static Task<bool> AsEntersAsync(
        IPlayerAgent agent, Player player, GameContext? view, string question, string sourceName,
        CancellationToken ct) =>
        AgentDecisions.Of(agent).Ask(
            new YesNo(player, new DecisionContext(DecisionReason.AsEnters, question)
            {
                View = view,
                SourceName = sourceName,
            }),
            ct);

    /// <summary>CR 701.22 — scry.</summary>
    public static Task<ScryAction.ScryDecision> ScryAsync(
        IPlayerAgent agent, Player player, GameContext? view, IReadOnlyList<ICard> peeked, CancellationToken ct) =>
        AgentDecisions.Of(agent).ScryAsync(player, view, peeked, ct);

    /// <summary>CR 701.22 — scry.</summary>
    public static async Task<ScryAction.ScryDecision> ScryAsync(
        this IDecisions decisions, Player player, GameContext? view, IReadOnlyList<ICard> peeked,
        CancellationToken ct = default)
    {
        var separated = await decisions.Ask(
            new Separate(player, new DecisionContext(DecisionReason.Scry) { View = view }, peeked),
            ct).ConfigureAwait(false);
        return new ScryAction.ScryDecision(ToBottom: separated.Rest, TopOrder: separated.Kept);
    }

    /// <summary>CR 701.25 — surveil.</summary>
    public static Task<SurveilAction.SurveilDecision> SurveilAsync(
        IPlayerAgent agent, Player player, GameContext? view, IReadOnlyList<ICard> peeked, CancellationToken ct) =>
        AgentDecisions.Of(agent).SurveilAsync(player, view, peeked, ct);

    /// <summary>CR 701.25 — surveil.</summary>
    public static async Task<SurveilAction.SurveilDecision> SurveilAsync(
        this IDecisions decisions, Player player, GameContext? view, IReadOnlyList<ICard> peeked,
        CancellationToken ct = default)
    {
        var separated = await decisions.Ask(
            new Separate(player, new DecisionContext(DecisionReason.Surveil) { View = view }, peeked),
            ct).ConfigureAwait(false);
        return new SurveilAction.SurveilDecision(ToGraveyard: separated.Rest, TopOrder: separated.Kept);
    }

    // A card taken from a library. The record says what the asked player looks
    // at (ChooseOne.Shown), and a person is shown that and nothing more: a
    // library is hidden (CR 401.2) except to the player searching it or to the
    // cards an effect has them look at. Asked under another player's control,
    // the controller sees the same (CR 720.1).

    /// <inheritdoc cref="SearchLibraryAsync(IDecisions, Player, GameContext?, IReadOnlyList{ICard}, string, CancellationToken, bool)"/>
    public static Task<ICard?> SearchLibraryAsync(
        IPlayerAgent agent, Player searcher, GameContext? view, IReadOnlyList<ICard> candidates, string label,
        CancellationToken ct, bool mayDecline = true) =>
        AgentDecisions.Of(agent).SearchLibraryAsync(searcher, view, candidates, label, ct, mayDecline);

    /// <summary>
    /// CR 701.23a — a card found by a search of <paramref name="searcher"/>'s
    /// library: they look at all of it. A candidate from elsewhere ("your
    /// library and/or graveyard") is shown with it. A search for a card with a
    /// stated quality may find nothing (CR 701.23b), as may a "you may" or an
    /// "up to". <paramref name="mayDecline"/> is false where a card must be
    /// taken; the channel then refuses "none", and the seat's prompt offers none
    /// (#5199). A search for just "a card" must find one (CR 701.23d); the
    /// searches do not all say so yet (#5132).
    /// </summary>
    public static Task<ICard?> SearchLibraryAsync(
        this IDecisions decisions, Player searcher, GameContext? view, IReadOnlyList<ICard> candidates,
        string label, CancellationToken ct = default, bool mayDecline = true)
    {
        var library = searcher.Zones.Library.GetCards().ToList();
        library.AddRange(candidates.Except(library).ToList());
        return decisions.Ask(
            LibraryCard(DecisionReason.LibrarySearch, searcher, view, library, candidates, label, mayDecline), ct);
    }

    /// <summary>
    /// CR 701.20e — one of <paramref name="candidates"/> among
    /// <paramref name="lookedAt"/>, the cards an effect has the player look at
    /// (the top few of a library, cards revealed, milled or exiled). Only
    /// those are shown; this is not a search. <paramref name="mayDecline"/> is
    /// false where a card must be taken: "put one of them into your hand" (CR
    /// 608.2d). The channel then refuses "none", and the seat's prompt offers
    /// none (#5199).
    /// </summary>
    public static Task<ICard?> FromLookedAtAsync(
        this IDecisions decisions, Player player, GameContext? view, IReadOnlyList<ICard> lookedAt,
        IReadOnlyList<ICard> candidates, string label, CancellationToken ct = default, bool mayDecline = true) =>
        decisions.Ask(
            LibraryCard(DecisionReason.LookedAt, player, view, [.. lookedAt], candidates, label, mayDecline), ct);

    private static ChooseOne<ICard> LibraryCard(
        DecisionReason reason, Player player, GameContext? view, IReadOnlyList<ICard> shown,
        IReadOnlyList<ICard> candidates, string label, bool mayDecline) =>
        new(
            player,
            new DecisionContext(reason, label) { View = view, Intent = BotIntent.Tutor },
            candidates,
            mayDecline)
        {
            Shown = shown,
        };

    // A card picked from a hand, the battlefield, a pile or revealed cards
    // (#5172). Each says whether none may be taken. Where one must be (CR
    // 609.3), the channel refuses "none" and a card that was not offered, and
    // takes the asking code's own pick; the caller offers at least one.

    /// <summary>A card of a hand that must be chosen.</summary>
    /// <param name="handOf">Whose hand, where it is not the asked player's own
    /// ("you choose a card from it").</param>
    /// <param name="otherwise">The pick where the seat gives none; the first
    /// candidate when not given.</param>
    public static async Task<ICard> FromHandAsync(
        this IDecisions decisions, Player player, IReadOnlyList<ICard> candidates, BotIntent intent,
        Player? handOf = null, ICard? otherwise = null, CancellationToken ct = default) =>
        (await decisions.Ask(HandCard(player, handOf, candidates, intent, optional: false, otherwise), ct)
            .ConfigureAwait(false))!;

    /// <summary>"You may": a card of the player's hand, or none.</summary>
    public static Task<ICard?> MayFromHandAsync(
        this IDecisions decisions, Player player, IReadOnlyList<ICard> candidates, BotIntent intent,
        CancellationToken ct = default) =>
        decisions.Ask(HandCard(player, null, candidates, intent, optional: true, otherwise: null), ct);

    /// <summary>CR 401.4 — <paramref name="count"/> cards of the player's hand,
    /// in the order chosen.</summary>
    public static Task<IReadOnlyList<ICard>> OrderFromHandAsync(
        this IDecisions decisions, Player player, IReadOnlyList<ICard> hand, int count, BotIntent intent,
        CancellationToken ct = default) =>
        decisions.Ask(
            new ChooseOrder<ICard>(
                player,
                new DecisionContext(DecisionReason.OrderFromHand) { Intent = intent, Chooser = player },
                hand,
                count),
            ct);

    /// <summary>A permanent that must be chosen.</summary>
    public static async Task<ICard> FromBattlefieldAsync(
        this IDecisions decisions, Player player, IReadOnlyList<ICard> candidates, BotIntent intent,
        CancellationToken ct = default) =>
        (await decisions.Ask(PermanentCard(player, candidates, intent, optional: false), ct).ConfigureAwait(false))!;

    /// <summary>Any number from <paramref name="min"/> to <paramref name="max"/>
    /// of the permanents, to sacrifice (CR 701.21a).</summary>
    public static Task<IReadOnlyList<ICard>> SacrificeSomeAsync(
        this IDecisions decisions, Player player, GameContext? view, IReadOnlyList<ICard> candidates, int min,
        int max, BotIntent intent, CancellationToken ct = default) =>
        decisions.Ask(
            new ChooseSome<ICard>(
                player,
                new DecisionContext(DecisionReason.Sacrifice) { View = view, Intent = intent },
                candidates,
                min,
                max),
            ct);

    /// <summary>A card of a pile that must be chosen.</summary>
    public static async Task<ICard> FromPileAsync(
        this IDecisions decisions, Player player, IReadOnlyList<ICard> candidates, string label, BotIntent intent,
        CancellationToken ct = default) =>
        (await decisions.Ask(PileCard(player, candidates, label, intent, optional: false), ct).ConfigureAwait(false))!;

    /// <summary>"You may": a card of a pile, or none.</summary>
    public static Task<ICard?> MayFromPileAsync(
        this IDecisions decisions, Player player, IReadOnlyList<ICard> candidates, string label, BotIntent intent,
        CancellationToken ct = default) =>
        decisions.Ask(PileCard(player, candidates, label, intent, optional: true), ct);

    /// <summary>One of <paramref name="eligible"/> among the cards revealed.</summary>
    public static Task<ICard?> FromRevealedAsync(
        this IDecisions decisions, Player player, GameContext? view, IReadOnlyList<ICard> revealed,
        IReadOnlyList<ICard> eligible, bool optional, string label, CancellationToken ct = default) =>
        decisions.Ask(
            new ChooseOne<ICard>(
                player, new DecisionContext(DecisionReason.FromRevealed, label) { View = view }, eligible, optional)
            {
                Shown = revealed,
            },
            ct);

    /// <summary>One of <paramref name="eligible"/> among the cards revealed.</summary>
    public static Task<ICard?> FromRevealedAsync(
        IPlayerAgent agent, Player player, GameContext? view, IReadOnlyList<ICard> revealed,
        IReadOnlyList<ICard> eligible, bool optional, string label, CancellationToken ct) =>
        AgentDecisions.Of(agent).FromRevealedAsync(player, view, revealed, eligible, optional, label, ct);

    /// <summary>A card of a pile (a graveyard, the cards outside the game).</summary>
    public static Task<ICard?> FromPileAsync(
        IPlayerAgent agent, Player player, IReadOnlyList<ICard> candidates, string label, BotIntent intent,
        bool optional, CancellationToken ct) =>
        AgentDecisions.Of(agent).Ask(PileCard(player, candidates, label, intent, optional), ct);

    /// <summary>A permanent; <paramref name="optional"/> only for a "you may".
    /// Otherwise one must be chosen and the answer is never null.</summary>
    public static Task<ICard?> FromBattlefieldAsync(
        IPlayerAgent agent, Player player, IReadOnlyList<ICard> candidates, BotIntent intent, CancellationToken ct,
        bool optional = false) =>
        AgentDecisions.Of(agent).Ask(PermanentCard(player, candidates, intent, optional), ct);

    private static ChooseOne<ICard> HandCard(
        Player player, Player? handOf, IReadOnlyList<ICard> candidates, BotIntent intent, bool optional,
        ICard? otherwise) =>
        new(
            player,
            new DecisionContext(DecisionReason.FromHand) { Intent = intent, Chooser = handOf ?? player },
            candidates,
            optional)
        {
            Suggested = otherwise,
        };

    private static ChooseOne<ICard> PermanentCard(
        Player player, IReadOnlyList<ICard> candidates, BotIntent intent, bool optional) =>
        new(
            player,
            new DecisionContext(DecisionReason.FromBattlefield) { Intent = intent, Chooser = player },
            candidates,
            optional);

    private static ChooseOne<ICard> PileCard(
        Player player, IReadOnlyList<ICard> candidates, string label, BotIntent intent, bool optional) =>
        new(
            player,
            new DecisionContext(DecisionReason.FromPile, label) { Intent = intent, Chooser = player },
            candidates,
            optional);
}
