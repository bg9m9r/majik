using Majik.Core.Abilities;
using Majik.Core.Game;
using Majik.Core.Players;

namespace Majik.Core.Services;

/// <summary>
/// CR 101.4 — APNAP order ("active player, nonactive player"): the active
/// player first, then each other player in turn order. The one place the
/// engine puts players, or what belongs to them, in that order, at any number
/// of seats:
/// <list type="bullet">
/// <item><see cref="Players(IReadOnlyList{Player}, Player?)"/> — the players
/// of a game.</item>
/// <item><see cref="By{T}"/> — anything that has a player (the players of an
/// "each opponent", the owners of several cards, the events one happening is
/// for each player it affects, CR 616.1).</item>
/// <item><see cref="Triggers"/> — the triggered abilities waiting to go on
/// the stack (CR 603.3b).</item>
/// </list>
/// Asking each player a question in this order is
/// <see cref="Decisions.ApnapDecisions.AskInApnapOrder"/>, which reads the
/// order here. Nothing else orders players or their triggers
/// (<c>ApnapOrderGuardTests</c>).
/// </summary>
public static class ApnapOrdering
{
    /// <summary>
    /// CR 101.4 — the players in APNAP order: the active player, then the
    /// others in turn order. <paramref name="inTurnOrder"/> is the game's
    /// player list. With no active player (before the first turn) it is the
    /// turn order as it stands.
    /// </summary>
    public static IReadOnlyList<Player> Players(IReadOnlyList<Player> inTurnOrder, Player? activePlayer)
    {
        ArgumentNullException.ThrowIfNull(inTurnOrder);
        if (activePlayer is null) return inTurnOrder;

        var first = SeatOf(inTurnOrder, activePlayer);
        if (first <= 0) return inTurnOrder;
        var ordered = new List<Player>(inTurnOrder.Count);
        for (var i = 0; i < inTurnOrder.Count; i++) ordered.Add(inTurnOrder[(first + i) % inTurnOrder.Count]);
        return ordered;
    }

    /// <summary>
    /// CR 101.4 — <see cref="Players(IReadOnlyList{Player}, Player?)"/> for
    /// code that holds the players of the running game but no view of it (a
    /// state-based action, a sweep of every battlefield): the active player
    /// is the one whose turn the game says it is
    /// (<see cref="Rules.CastingRestrictions.ActivePlayerId"/>).
    /// </summary>
    public static IReadOnlyList<Player> PlayersThisTurn(IReadOnlyList<Player> inTurnOrder) =>
        Players(inTurnOrder, ActiveAmong(inTurnOrder));

    /// <summary>The player among <paramref name="inTurnOrder"/> whose turn the
    /// running game says it is; null before the first turn or outside a game.</summary>
    public static Player? ActiveAmong(IReadOnlyList<Player> inTurnOrder)
    {
        ArgumentNullException.ThrowIfNull(inTurnOrder);
        if (Rules.CastingRestrictions.ActivePlayerId is not { } id) return null;
        for (var i = 0; i < inTurnOrder.Count; i++)
        {
            if (inTurnOrder[i] is { } player && player.Id == id) return player;
        }
        return null;
    }

    /// <summary>
    /// CR 101.4, 800.4a — the players of <paramref name="game"/> who are still
    /// in it, in APNAP order: who an "each player" asks, and in what order.
    /// </summary>
    public static IReadOnlyList<Player> Players(GameContext game)
    {
        ArgumentNullException.ThrowIfNull(game);
        return StillIn(Players(game.AllPlayers, game.ActivePlayer));
    }

    /// <summary>
    /// CR 101.4, 102.2, 800.4a — the opponents of <paramref name="player"/>
    /// still in <paramref name="game"/>, in APNAP order: who an "each
    /// opponent" asks, and in what order.
    /// </summary>
    public static IReadOnlyList<Player> Opponents(GameContext game, Player player)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(player);
        var ordered = Players(game.AllPlayers, game.ActivePlayer);
        var opponents = new List<Player>(Math.Max(0, ordered.Count - 1));
        for (var i = 0; i < ordered.Count; i++)
        {
            var other = ordered[i];
            if (other is null || other.HasLost || ReferenceEquals(other, player)) continue;
            opponents.Add(other);
        }
        return opponents;
    }

    /// <summary>
    /// CR 101.4 — <paramref name="items"/> in the APNAP order of the player
    /// each belongs to; those of one player stay in the order given. An item
    /// of nobody, or of a player with no seat in
    /// <paramref name="inTurnOrder"/>, comes after the seated players', in the
    /// order given.
    /// </summary>
    public static IReadOnlyList<T> By<T>(
        IEnumerable<T> items, Func<T, Player?> playerOf, IReadOnlyList<Player> inTurnOrder, Player? activePlayer)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(playerOf);
        var apnap = Players(inTurnOrder, activePlayer);

        var all = items as IReadOnlyList<T> ?? items.ToList();
        if (all.Count < 2) return all;
        var ranked = new List<(int Rank, int Index, T Item)>(all.Count);
        for (var i = 0; i < all.Count; i++)
        {
            var seat = playerOf(all[i]) is { } player ? SeatOf(apnap, player) : -1;
            ranked.Add((seat < 0 ? int.MaxValue : seat, i, all[i]));
        }
        ranked.Sort(static (a, b) => a.Rank != b.Rank ? a.Rank.CompareTo(b.Rank) : a.Index.CompareTo(b.Index));
        var ordered = new List<T>(ranked.Count);
        foreach (var entry in ranked) ordered.Add(entry.Item);
        return ordered;
    }

    /// <summary>
    /// CR 603.3b — the order triggered abilities that have triggered since a
    /// player last had priority go on the stack, in two parts. First each
    /// player in APNAP order puts on the stack the abilities they control whose
    /// trigger condition is not another ability triggering; then each player
    /// in APNAP order puts on the rest (<see cref="IAbilityTriggeredCondition"/>),
    /// so an ability that triggered on another's triggering is above it and
    /// resolves first. One group for each player in each part, in the order
    /// the groups go on the stack; a player with nothing in a part has no
    /// group in it.
    ///
    /// <para>Within a group the abilities are in the order given (the order
    /// they triggered): the order their controller is shown, and may change
    /// (CR 603.3b), which is the caller's to ask. With nobody to ask they go
    /// on in <see cref="TriggerGroup.InTimestampOrder"/>.</para>
    /// </summary>
    public static IReadOnlyList<TriggerGroup> Triggers(
        IEnumerable<ITriggeredAbility> pending, IReadOnlyList<Player> inTurnOrder, Player? activePlayer)
    {
        ArgumentNullException.ThrowIfNull(pending);
        ArgumentNullException.ThrowIfNull(inTurnOrder);

        var all = pending as IReadOnlyList<ITriggeredAbility> ?? pending.ToList();
        var groups = new List<TriggerGroup>();
        AddPart(onAnotherTriggering: false);
        AddPart(onAnotherTriggering: true);
        return groups;

        void AddPart(bool onAnotherTriggering)
        {
            var part = new List<ITriggeredAbility>();
            for (var i = 0; i < all.Count; i++)
            {
                if (all[i].Condition is IAbilityTriggeredCondition == onAnotherTriggering) part.Add(all[i]);
            }
            if (part.Count == 0) return;

            List<ITriggeredAbility>? group = null;
            foreach (var ability in By(part, static a => a.Controller, inTurnOrder, activePlayer))
            {
                if (group is null || !ReferenceEquals(group[0].Controller, ability.Controller))
                {
                    Close(group);
                    group = new List<ITriggeredAbility>();
                }
                group.Add(ability);
            }
            Close(group);
        }

        void Close(List<ITriggeredAbility>? group)
        {
            if (group is null) return;
            groups.Add(new TriggerGroup(group[0].Controller, group));
        }
    }

    private static int SeatOf(IReadOnlyList<Player> players, Player player)
    {
        for (var i = 0; i < players.Count; i++)
        {
            if (players[i] is { } seated && (ReferenceEquals(seated, player) || seated.Id == player.Id)) return i;
        }
        return -1;
    }

    private static IReadOnlyList<Player> StillIn(IReadOnlyList<Player> players)
    {
        var anyOut = false;
        for (var i = 0; i < players.Count && !anyOut; i++) anyOut = players[i] is null || players[i].HasLost;
        if (!anyOut) return players;
        var still = new List<Player>(players.Count);
        for (var i = 0; i < players.Count; i++)
        {
            // CR 800.4a — a player who has left the game does and chooses nothing.
            if (players[i] is { HasLost: false } player) still.Add(player);
        }
        return still;
    }
}

/// <summary>
/// CR 603.3b — the triggered abilities one player puts on the stack together,
/// in one of the rule's two parts (<see cref="ApnapOrdering.Triggers"/>).
/// </summary>
/// <param name="Controller">The player who controls them, and may order them.</param>
/// <param name="Abilities">The abilities, in the order they triggered.</param>
public sealed record TriggerGroup(Player Controller, IReadOnlyList<ITriggeredAbility> Abilities)
{
    /// <summary>
    /// The abilities by timestamp, oldest first: the order they go on the
    /// stack when nobody answers for their controller (the same in every
    /// replay). Abilities with one timestamp stay in the order they triggered.
    /// </summary>
    public IReadOnlyList<ITriggeredAbility> InTimestampOrder() =>
        Abilities.Count < 2 ? Abilities : Abilities.OrderBy(static a => a.Timestamp).ToList();
}
