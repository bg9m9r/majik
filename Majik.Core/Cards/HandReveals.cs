using System.Runtime.CompilerServices;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.Cards;

/// <summary>
/// CR 701.20 (reveal) / CR 400.2 (the hand is a hidden zone): who may currently see a card
/// in its owner's hand.
/// <para>
/// A reveal shows the card to every player. A "look at" shows it to one
/// player only. Either lasts while the revealing effect or cost is
/// being carried out, so the caller disposes the grant when the effect
/// finishes, unless the card says it stays revealed (<see cref="KeepRevealed"/>).
/// It always ends when the card leaves the hand: the card becomes a new
/// object (CR 400.7), recorded here as a changed <see cref="Card.ZoneChangeCount"/>.
/// </para>
/// <para>
/// The state sent to each client reads <see cref="IsVisibleTo"/> and
/// <see cref="IsSeenByAnotherPlayer"/>. Grants are kept per card and die
/// with the card object.
/// </para>
/// </summary>
public static class HandReveals
{
    private sealed class Grant
    {
        public required IReadOnlyCollection<Player>? Viewers { get; init; } // null: every player
        public required int ZoneChangeCount { get; init; }
        public bool Ended { get; set; }
    }

    private sealed class Scope : IDisposable
    {
        private readonly List<(ICard Card, Grant Grant)> _grants;
        public Scope(List<(ICard, Grant)> grants) => _grants = grants;

        public void Dispose()
        {
            foreach (var (card, grant) in _grants)
            {
                lock (Lists.GetOrCreateValue(card)) grant.Ended = true;
            }
        }
    }

    private static readonly ConditionalWeakTable<ICard, List<Grant>> Lists = new();

    /// <summary>Reveal <paramref name="cards"/> to every player until the
    /// returned scope is disposed (or each card leaves its hand).</summary>
    public static IDisposable RevealToAll(IEnumerable<ICard> cards) => Add(cards, viewers: null);

    /// <summary>Let <paramref name="viewer"/> look at <paramref name="cards"/>
    /// until the returned scope is disposed (or each card leaves
    /// its hand). No other player sees them.</summary>
    public static IDisposable ShowTo(Player viewer, IEnumerable<ICard> cards)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        return Add(cards, new[] { viewer });
    }

    /// <summary>A card whose text keeps it revealed: revealed to every player
    /// until it leaves the hand.</summary>
    public static void KeepRevealed(ICard card) => Add(new[] { card }, viewers: null);

    /// <summary>True when <paramref name="viewer"/> may see <paramref name="card"/>
    /// in its owner's hand: the owner always may; another player only under a
    /// live reveal or look that includes them.</summary>
    public static bool IsVisibleTo(ICard card, Player viewer)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(viewer);
        if (ReferenceEquals(card.Owner, viewer)) return true;
        return LiveGrants(card).Any(g => g.Viewers is null || g.Viewers.Contains(viewer));
    }

    /// <summary>True when a player other than the owner can currently see
    /// <paramref name="card"/> in its owner's hand.</summary>
    public static bool IsSeenByAnotherPlayer(ICard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        return LiveGrants(card).Any(g => g.Viewers is null || g.Viewers.Any(v => !ReferenceEquals(v, card.Owner)));
    }

    private static IDisposable Add(IEnumerable<ICard> cards, IReadOnlyCollection<Player>? viewers)
    {
        ArgumentNullException.ThrowIfNull(cards);
        var added = new List<(ICard, Grant)>();
        foreach (var card in cards)
        {
            if (card.Zone != ZoneType.Hand) continue;
            var grant = new Grant { Viewers = viewers, ZoneChangeCount = ZoneChanges(card) };
            var list = Lists.GetOrCreateValue(card);
            lock (list)
            {
                list.RemoveAll(g => g.Ended || g.ZoneChangeCount != grant.ZoneChangeCount);
                list.Add(grant);
            }
            added.Add((card, grant));
        }
        return new Scope(added);
    }

    private static List<Grant> LiveGrants(ICard card)
    {
        if (card.Zone != ZoneType.Hand || !Lists.TryGetValue(card, out var list)) return new List<Grant>();
        var count = ZoneChanges(card);
        lock (list) return list.Where(g => !g.Ended && g.ZoneChangeCount == count).ToList();
    }

    private static int ZoneChanges(ICard card) => card is Card c ? c.ZoneChangeCount : 0;
}
