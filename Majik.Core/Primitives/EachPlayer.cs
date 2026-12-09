using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Decisions;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.Zones;

namespace Majik.Core.Primitives;

/// <summary>
/// "Each player …" and "each opponent …" where the players choose (CR 101.4):
/// they choose in APNAP order, the active player first and then each other
/// player in turn order, each knowing what the players before chose, and then
/// what they chose happens together. The one way card code asks several
/// players the same thing: it goes through
/// <see cref="ApnapDecisions.AskInApnapOrder{TAnswer}(IDecisions, Game.GameContext, IEnumerable{Player}, Func{Player, IReadOnlyList{Answered{TAnswer}}, Decision{TAnswer}?}, CancellationToken)"/>
/// on the resolving game's decisions channel. No card loops over players and
/// asks each (<c>ApnapOrderGuardTests</c>).
/// </summary>
public static class EachPlayer
{
    /// <summary>
    /// CR 101.4, 800.4a — the players an "each player" of this resolution
    /// covers, in APNAP order. Empty with no game.
    /// </summary>
    public static IReadOnlyList<Player> Of(ResolutionContext rc)
    {
        ArgumentNullException.ThrowIfNull(rc);
        return rc.Game is { } game ? ApnapOrdering.Players(game) : Array.Empty<Player>();
    }

    /// <summary>
    /// <see cref="Of(ResolutionContext)"/>, or, when the effect is run with no
    /// game, <paramref name="otherwise"/> as listed (nobody is the active
    /// player there).
    /// </summary>
    public static IReadOnlyList<Player> Of(ResolutionContext rc, IReadOnlyList<Player>? otherwise)
    {
        ArgumentNullException.ThrowIfNull(rc);
        if (rc.Game is { } game) return ApnapOrdering.Players(game);
        return otherwise is null ? Array.Empty<Player>() : otherwise.Where(static p => p is { HasLost: false }).ToList();
    }

    /// <summary>
    /// CR 101.4, 102.2, 800.4a — the players an "each opponent" of
    /// <paramref name="player"/> covers in this resolution, in APNAP order.
    /// Empty with no game.
    /// </summary>
    public static IReadOnlyList<Player> OpponentsOf(ResolutionContext rc, Player player)
    {
        ArgumentNullException.ThrowIfNull(rc);
        return rc.Game is { } game ? ApnapOrdering.Opponents(game, player) : Array.Empty<Player>();
    }

    /// <summary>
    /// CR 101.4 — asks one decision of each of <paramref name="players"/> in
    /// APNAP order and returns the answers in the order given; the caller then
    /// carries them out together. <paramref name="decisionFor"/> builds a
    /// player's decision from the earlier answers and returns null for a
    /// player with nothing to choose; it only reads (CR 101.4d: it is asked
    /// again as the order restarts).
    ///
    /// <para>An answer the decision does not allow is replaced by the
    /// decision's fallback, here and nowhere in the calling card, until the
    /// channel refuses it itself (step 8.2).</para>
    /// </summary>
    /// <param name="through">How to ask, where the caller says (a test seat);
    /// null: the resolution's channel.</param>
    public static async Task<IReadOnlyList<Answered<TAnswer>>> ChooseAsync<TAnswer>(
        ResolutionContext rc,
        IEnumerable<Player> players,
        Func<Player, IReadOnlyList<Answered<TAnswer>>, Decision<TAnswer>?> decisionFor,
        IDecisions? through = null)
    {
        ArgumentNullException.ThrowIfNull(rc);
        ArgumentNullException.ThrowIfNull(players);
        ArgumentNullException.ThrowIfNull(decisionFor);

        var decisions = through ?? rc.Decisions;
        var asked = new Dictionary<Player, Decision<TAnswer>>(ReferenceEqualityComparer.Instance);
        Decision<TAnswer>? Remembered(Player player, IReadOnlyList<Answered<TAnswer>> earlier)
        {
            var decision = decisionFor(player, earlier);
            if (decision is not null) asked[player] = decision;
            return decision;
        }

        IReadOnlyList<Answered<TAnswer>> answers;
        if (rc.Game is { } game)
        {
            answers = await decisions.AskInApnapOrder<TAnswer>(game, players, Remembered, rc.Ct).ConfigureAwait(false);
        }
        else
        {
            // No game says whose turn it is: the players as listed.
            var listed = players.Where(static p => p is not null).ToList();
            answers = await decisions.AskInApnapOrder<TAnswer>(listed, active: null, Remembered, rc.Ct).ConfigureAwait(false);
        }

        var judged = new List<Answered<TAnswer>>(answers.Count);
        foreach (var given in answers)
        {
            var decision = asked[given.Player];
            judged.Add(decision.Check(given.Answer).IsLegal ? given : given with { Answer = decision.Fallback });
        }
        return judged;
    }

    /// <summary>
    /// The decision that asks <paramref name="player"/> which of
    /// <paramref name="eligible"/> to sacrifice, through the battlefield
    /// prompt (CR 701.21a: the player who sacrifices chooses; it is not a
    /// target). Null when there is nothing to sacrifice. For the cards that
    /// ask this way until #4063 moves them; anything else asks the shared
    /// sacrifice question, <see cref="SacrificeChoice.Decision"/>.
    /// </summary>
    public static ChooseOne<ICard>? SacrificeDecision(
        ResolutionContext rc,
        Player player,
        IReadOnlyList<ICard> eligible,
        string prompt,
        bool optional = false)
    {
        ArgumentNullException.ThrowIfNull(rc);
        ArgumentNullException.ThrowIfNull(player);
        if (eligible is null || eligible.Count == 0) return null;
        return new ChooseOne<ICard>(
            player,
            new DecisionContext(DecisionReason.FromBattlefield, prompt)
            {
                View = rc.Game?.AsSeenBy(player),
                Intent = BotIntent.Sacrifice,
            },
            eligible,
            optional);
    }

    /// <summary>
    /// The decision that asks <paramref name="player"/> which card of their
    /// hand to discard (CR 701.9a). Null with an empty hand. The cards other
    /// players chose are no part of it (CR 101.4a: a choice of hidden cards
    /// stays hidden until all are made).
    /// </summary>
    public static ChooseOne<ICard>? DiscardDecision(ResolutionContext rc, Player player, string prompt = "Choose a card to discard")
    {
        ArgumentNullException.ThrowIfNull(rc);
        ArgumentNullException.ThrowIfNull(player);
        var hand = player.Zones.Hand.GetCards().ToList();
        if (hand.Count == 0) return null;
        return new ChooseOne<ICard>(
            player,
            new DecisionContext(DecisionReason.FromHand, prompt)
            {
                View = rc.Game?.AsSeenBy(player),
                Intent = BotIntent.Discard,
            },
            hand);
    }

    /// <summary>
    /// "Each [of <paramref name="players"/>] sacrifices a [kind]" (CR 701.21a,
    /// 101.4): each chooses one permanent of the kind they control, in APNAP
    /// order, and then the chosen permanents are sacrificed together. A player
    /// who controls none sacrifices nothing. Returns what was sacrificed, by
    /// whom.
    /// </summary>
    public static async Task<IReadOnlyList<Answered<Permanent>>> SacrificeAsync(
        ResolutionContext rc,
        IEnumerable<Player> players,
        Func<Permanent, bool> kind,
        string prompt,
        IEventBus? eventBus = null,
        IDecisions? through = null)
    {
        ArgumentNullException.ThrowIfNull(kind);
        var chosen = await ChooseAsync<ICard?>(
            rc,
            players,
            (player, _) => SacrificeDecision(
                rc, player, SacrificeChoice.Eligible(player, kind).Cast<ICard>().ToList(), prompt),
            through).ConfigureAwait(false);
        return Sacrifice(rc, chosen, eventBus);
    }

    /// <summary>
    /// CR 101.4 — carries out the sacrifices players chose
    /// (<see cref="SacrificeDecision"/>) together: every choice was made
    /// before any permanent leaves. Returns what was sacrificed, by whom.
    /// </summary>
    public static IReadOnlyList<Answered<Permanent>> Sacrifice(
        ResolutionContext rc, IEnumerable<Answered<ICard?>> chosen, IEventBus? eventBus = null)
    {
        ArgumentNullException.ThrowIfNull(rc);
        ArgumentNullException.ThrowIfNull(chosen);
        var bus = ResolvingGame.EventBus(rc, eventBus);
        var sacrificed = new List<Answered<Permanent>>();
        // CR 101.4, 603.10a — the chosen permanents are sacrificed at the same time (#5293).
        using var together = ZoneService.SimultaneouslyIn(rc.Controller);
        foreach (var (player, pick) in chosen)
        {
            if (pick is not Permanent permanent || permanent.Zone != ZoneType.Battlefield) continue;
            if (bus is null) Fx.Sacrifice(permanent);
            else Fx.Sacrifice(permanent, player, bus);
            sacrificed.Add(new Answered<Permanent>(player, permanent));
        }
        return sacrificed;
    }

    /// <summary>
    /// "Each [of <paramref name="players"/>] discards a card" (CR 701.9a,
    /// 101.4): each chooses a card of their hand, in APNAP order, and then the
    /// chosen cards are discarded together. A player with no hand discards
    /// nothing. Returns what was discarded, by whom.
    /// </summary>
    public static async Task<IReadOnlyList<Answered<ICard>>> DiscardAsync(
        ResolutionContext rc,
        IEnumerable<Player> players,
        IEventBus? eventBus = null,
        IDecisions? through = null)
    {
        var chosen = await ChooseAsync<ICard?>(
            rc, players, (player, _) => DiscardDecision(rc, player), through).ConfigureAwait(false);
        return Discard(rc, chosen, eventBus);
    }

    /// <summary>
    /// CR 101.4 — carries out the discards players chose
    /// (<see cref="DiscardDecision"/>) together. Returns what was discarded,
    /// by whom.
    /// </summary>
    public static IReadOnlyList<Answered<ICard>> Discard(
        ResolutionContext rc, IEnumerable<Answered<ICard?>> chosen, IEventBus? eventBus = null)
    {
        ArgumentNullException.ThrowIfNull(rc);
        ArgumentNullException.ThrowIfNull(chosen);
        var bus = ResolvingGame.EventBus(rc, eventBus);
        var discarded = new List<Answered<ICard>>();
        foreach (var (player, pick) in chosen)
        {
            if (pick is null || pick.Zone != ZoneType.Hand) continue;
            Fx.DiscardCard(player, pick, wasCost: false, bus);
            discarded.Add(new Answered<ICard>(player, pick));
        }
        return discarded;
    }
}
