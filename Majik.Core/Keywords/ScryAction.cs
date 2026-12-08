using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Keywords;

/// <summary>
/// CR 701.22 — Scry N: look at top N cards of your library,
/// then put any number of them on the bottom of your library and the rest
/// back on top in any order. Requires a player agent decision in the
/// general case; this helper takes the decision pre-resolved as
/// <see cref="ScryDecision"/>.
/// </summary>
public static class ScryAction
{
    public sealed record ScryDecision(
        IReadOnlyList<ICard> ToBottom,
        IReadOnlyList<ICard> TopOrder);

    /// <summary>Reveal the top N cards (read-only peek for the agent).</summary>
    public static IReadOnlyList<ICard> Peek(Player player, int n) =>
        player.Zones.Library.GetCards().Take(n).ToList();

    /// <summary>
    /// The one entry point of scry (CR 701.22): applies the agent's decision and
    /// tells the game the player scried. <paramref name="n"/> is the printed
    /// number, also when the library holds fewer cards; <paramref name="decision"/>
    /// partitions the cards looked at. Scry 0 is nothing (CR 701.22b).
    /// "Look at the top N cards, then put them back" is not a scry: that is
    /// <see cref="PutBack"/>.
    /// </summary>
    public static void Apply(Player player, int n, ScryDecision decision)
    {
        if (player == null) throw new ArgumentNullException(nameof(player));
        var peeked = Peek(player, n);
        PutBack(player, n, decision);
        // CR 701.22b — scry 0 is no scry: nothing is told.
        if (n <= 0) return;
        // CR 701.22d — the player scried, also when there was no card to look at.
        Announce(player, n, peeked);
    }

    /// <summary>
    /// CR 701.22d — with no card to look at (an empty library) there is nothing
    /// to ask, and the player has still scried: tells the game and answers true.
    /// </summary>
    public static bool NothingToSee(Player player, int n, IReadOnlyList<ICard> peeked)
    {
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(peeked);
        if (peeked.Count > 0) return false;
        if (n > 0) Announce(player, n, peeked);
        return true;
    }

    private static void Announce(Player player, int n, IReadOnlyList<ICard> peeked) =>
        Majik.Core.Events.EventBusRegistry.Get(player)?.Publish(
            new Majik.Core.Events.KeywordActionEvent(KeywordActionFamilies.Scry, player, n, peeked));

    /// <summary>
    /// Puts the top <paramref name="n"/> cards of the library back as decided:
    /// the top-bound ones on top in the given order, the others on the bottom.
    /// The card movement of a scry, and of "look at the top cards, then put them
    /// back" effects, which are no scry.
    /// </summary>
    public static void PutBack(Player player, int n, ScryDecision decision)
    {
        if (player == null) throw new ArgumentNullException(nameof(player));
        if (decision == null) throw new ArgumentNullException(nameof(decision));

        var peeked = Peek(player, n);
        if (decision.ToBottom.Concat(decision.TopOrder).Count() != peeked.Count)
        {
            throw new InvalidOperationException("Scry decision must cover all peeked cards exactly once.");
        }
        if (peeked.Count == 0) return;

        // Remove all peeked cards from library.
        foreach (var c in peeked)
        {
            player.Zones.Library.RemoveCard(c);
        }

        // Re-insert top-bound first (order = caller's TopOrder; first = new top).
        // Library order: index 0 is the top. Insert in REVERSE so first listed ends on top.
        foreach (var c in decision.TopOrder.Reverse())
        {
            player.Zones.Library.AddCard(c);
            // AddCard appends; we need them at the front (top). Re-arrange.
        }

        // Naive: rebuild library top-first.
        var rest = player.Zones.Library.GetCards()
            .Where(c => !decision.TopOrder.Contains(c))
            .ToList();
        foreach (var c in player.Zones.Library.GetCards().ToList())
        {
            player.Zones.Library.RemoveCard(c);
        }
        foreach (var c in decision.TopOrder) player.Zones.Library.AddCard(c);
        foreach (var c in rest) player.Zones.Library.AddCard(c);
        foreach (var c in decision.ToBottom) player.Zones.Library.AddCard(c);
    }
}
