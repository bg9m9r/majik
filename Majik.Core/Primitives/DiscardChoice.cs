using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Decisions;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;

namespace Majik.Core.Primitives;

/// <summary>
/// What a discard instruction says about the cards (CR 701.9): how many, and
/// whether the player may stop short, which kind may be chosen, whether the
/// choice is made at all, and whether the player may discard one card of
/// another kind instead.
/// </summary>
/// <param name="Count">How many cards ("discards two cards").</param>
public sealed record DiscardRule(int Count)
{
    /// <summary>"Discards up to <see cref="Count"/> cards": the player may
    /// choose fewer, or none.</summary>
    public bool UpTo { get; init; }

    /// <summary>"Discards a [kind] card": only cards of the kind may be chosen.
    /// Null: any card of the hand.</summary>
    public Func<ICard, bool>? Kind { get; init; }

    /// <summary>"Discards <see cref="Count"/> cards unless they discard a
    /// [kind] card" (Bandit's Talent): the player may discard one card of this
    /// kind instead. Null: no such way out.</summary>
    public Func<ICard, bool>? InsteadKind { get; init; }

    /// <summary>"Discards <see cref="Count"/> cards at random" (CR 701.9b): nobody
    /// chooses; the game's random numbers do.</summary>
    public bool AtRandom { get; init; }

    /// <summary>The discard is paid as a cost ("pay {1} and discard a card"), not
    /// an effect: the event says so (<c>DiscardedEvent.WasCost</c>).</summary>
    public bool AsCost { get; init; }

    /// <summary>The wording a person sees.</summary>
    public string? Prompt { get; init; }

    /// <summary>The wording of the question of <see cref="InsteadKind"/>.</summary>
    public string? InsteadPrompt { get; init; }
}

/// <summary>
/// CR 701.9 — "discard a card", as an instruction: the one way an effect makes
/// players discard. Whoever discards chooses the cards from their hand
/// (CR 701.9a) unless the instruction says otherwise: at random
/// (<see cref="DiscardRule.AtRandom"/>, CR 701.9b) or with another way out
/// (<see cref="DiscardRule.InsteadKind"/>, "unless they discard a land card").
/// Every choice is a question to the discarding player's seat on the decisions
/// channel, in a person's game and a bot's alike; no discard takes a card of
/// the hand without asking (<c>DiscardChoiceGuardTests</c>).
///
/// <para>With several players (CR 101.4) they choose in APNAP order, each
/// knowing nothing of the others' hidden choices, and the chosen cards are
/// discarded together; a player asks about a card only when there is a choice:
/// a hand with no more cards than they must discard discards them all unasked.
/// Each card goes through <see cref="Fx.DiscardCard"/>, the one move of a
/// discard, so madness, "whenever you discard" and replacement effects see
/// it.</para>
/// </summary>
public static class DiscardChoice
{
    /// <summary>
    /// The question that asks <paramref name="player"/> which card of their hand to
    /// discard (CR 701.9a), among <paramref name="options"/> (the hand when
    /// null). Null with nothing to choose from. <paramref name="optional"/>: the
    /// player may choose none.
    /// </summary>
    public static ChooseOne<ICard>? Decision(
        ResolutionContext rc,
        Player player,
        string? prompt = null,
        IReadOnlyList<ICard>? options = null,
        bool optional = false,
        ICard? suggested = null)
    {
        ArgumentNullException.ThrowIfNull(rc);
        ArgumentNullException.ThrowIfNull(player);
        var cards = options ?? player.Zones.Hand.GetCards().ToList();
        if (cards.Count == 0) return null;
        return new ChooseOne<ICard>(
            player,
            new DecisionContext(DecisionReason.FromHand, prompt ?? "Choose a card to discard")
            {
                View = rc.Game?.AsSeenBy(player),
                Intent = BotIntent.Discard,
            },
            cards,
            optional)
        {
            Suggested = suggested,
        };
    }

    private static string PromptFor(int count) =>
        count == 1 ? "Choose a card to discard" : $"Choose {count} cards to discard";

    private static List<ICard> Eligible(Player player, DiscardRule rule) =>
        player.Zones.Hand.GetCards().Where(c => c.Zone == ZoneType.Hand && (rule.Kind is null || rule.Kind(c))).ToList();

    /// <summary>
    /// CR 701.9, 101.4 — each of <paramref name="players"/> discards as
    /// <paramref name="rule"/> says: they choose (or the game's random numbers
    /// do) in APNAP order, and then the cards are discarded together. A player
    /// with no card to discard discards nothing. Returns what was discarded, by
    /// whom, in the order the players chose.
    /// </summary>
    /// <param name="through">How to ask, where the caller says (a test seat);
    /// null: the resolution's channel.</param>
    public static async Task<IReadOnlyList<Answered<ICard>>> EachAsync(
        ResolutionContext rc,
        IEnumerable<Player> players,
        DiscardRule rule,
        IEventBus? eventBus = null,
        IDecisions? through = null)
    {
        ArgumentNullException.ThrowIfNull(rc);
        ArgumentNullException.ThrowIfNull(players);
        ArgumentNullException.ThrowIfNull(rule);
        var discarding = players.Where(static p => p is not null).ToList();
        var chosen = new List<Answered<ICard>>();
        if (rule.Count <= 0 || discarding.Count == 0) return chosen;

        if (rule.AtRandom)
        {
            // CR 701.9b — nobody chooses. The players in the order given: the
            // caller gives APNAP order (EachPlayer.Of).
            foreach (var (player, hand) in discarding.Select(p => (p, Eligible(p, rule))))
            {
                var random = Majik.Core.Random.GameRandomRegistry.Get(player);
                for (var i = 0; i < rule.Count && hand.Count > 0; i++)
                {
                    var pick = hand[random.Next(hand.Count)];
                    hand.Remove(pick);
                    chosen.Add(new Answered<ICard>(player, pick));
                }
            }
            return Carry(rc, chosen, eventBus, rule.AsCost);
        }

        // "Unless they discard a [kind] card": first, who takes the way out.
        var instead = new Dictionary<Player, ICard>(ReferenceEqualityComparer.Instance);
        if (rule.InsteadKind is { } kind && rule.Count > 1)
        {
            var offered = await EachPlayer.ChooseAsync<ICard?>(
                rc,
                discarding,
                (player, _) => Decision(
                    rc,
                    player,
                    rule.InsteadPrompt ?? "Choose a card to discard instead, or decline",
                    Eligible(player, rule).Where(kind).ToList(),
                    optional: true,
                    suggested: Eligible(player, rule).FirstOrDefault(kind)),
                through).ConfigureAwait(false);
            foreach (var (player, pick) in offered)
            {
                if (pick is not null) instead[player] = pick;
            }
        }

        // Each player chooses their cards one after another, through the prompt
        // of a card from the hand. The players choose in rounds, in APNAP order
        // within each; nothing leaves a hand until all have chosen.
        var picked = new Dictionary<Player, List<ICard>>(ReferenceEqualityComparer.Instance);
        var choosing = new List<Player>();
        foreach (var player in discarding)
        {
            picked[player] = new List<ICard>();
            if (instead.ContainsKey(player)) continue;
            var eligible = Eligible(player, rule);
            // No choice where every eligible card must go (CR 609.3): not asked.
            if (!rule.UpTo && eligible.Count <= rule.Count) picked[player].AddRange(eligible);
            else if (eligible.Count > 0) choosing.Add(player);
        }
        for (var round = 0; round < rule.Count && choosing.Count > 0; round++)
        {
            var answers = await EachPlayer.ChooseAsync<ICard?>(
                rc,
                choosing,
                (player, _) =>
                {
                    var remaining = Eligible(player, rule).Where(c => !picked[player].Contains(c)).ToList();
                    // Nothing to choose when the rest must go anyway (CR 609.3).
                    if (remaining.Count == 0) return null;
                    return Decision(
                        rc, player, rule.Prompt ?? PromptFor(rule.Count - round), remaining, optional: rule.UpTo);
                },
                through).ConfigureAwait(false);
            var stillChoosing = new List<Player>();
            foreach (var (player, pick) in answers)
            {
                if (pick is null) continue; // "up to": the player stops here.
                picked[player].Add(pick);
                stillChoosing.Add(player);
            }
            choosing = stillChoosing;
        }

        foreach (var player in discarding)
        {
            if (instead.TryGetValue(player, out var other))
            {
                chosen.Add(new Answered<ICard>(player, other));
                continue;
            }
            foreach (var card in picked[player]) chosen.Add(new Answered<ICard>(player, card));
        }
        return Carry(rc, chosen, eventBus, rule.AsCost);
    }

    /// <summary>
    /// CR 701.9 — <paramref name="player"/> discards as <paramref name="rule"/> says.
    /// Returns the cards discarded, in the order they were chosen.
    /// </summary>
    public static async Task<IReadOnlyList<ICard>> DiscardAsync(
        ResolutionContext rc,
        Player player,
        DiscardRule rule,
        IEventBus? eventBus = null,
        IDecisions? through = null)
    {
        ArgumentNullException.ThrowIfNull(player);
        var discarded = await EachAsync(rc, new[] { player }, rule, eventBus, through).ConfigureAwait(false);
        return discarded.Select(static d => d.Answer).ToList();
    }

    /// <summary><see cref="DiscardAsync(ResolutionContext, Player, DiscardRule, IEventBus?, IDecisions?)"/>
    /// of <paramref name="count"/> cards the player chooses.</summary>
    public static Task<IReadOnlyList<ICard>> DiscardAsync(
        ResolutionContext rc, Player player, int count, IEventBus? eventBus = null, IDecisions? through = null) =>
        DiscardAsync(rc, player, new DiscardRule(count), eventBus, through);

    /// <summary>
    /// CR 101.4 — carries out the discards chosen, every choice made before the
    /// first card leaves (each through <see cref="Fx.DiscardCard"/>, which
    /// resolves madness and replacements card by card). Cards that left the hand
    /// since they were chosen are not discarded.
    /// </summary>
    private static IReadOnlyList<Answered<ICard>> Carry(
        ResolutionContext rc, List<Answered<ICard>> chosen, IEventBus? eventBus, bool asCost)
    {
        var bus = ResolvingGame.EventBus(rc, eventBus);
        var discarded = new List<Answered<ICard>>();
        foreach (var (player, card) in chosen)
        {
            if (card.Zone != ZoneType.Hand) continue;
            Fx.DiscardCard(player, card, wasCost: asCost, bus);
            discarded.Add(new Answered<ICard>(player, card));
        }
        return discarded;
    }
}
