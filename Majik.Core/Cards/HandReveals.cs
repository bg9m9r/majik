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
/// object (CR 400.7) with its own grants.
/// </para>
/// <para>
/// The state sent to each client reads <see cref="IsVisibleTo"/> and
/// <see cref="IsSeenByAnotherPlayer"/>. Grants are kept per card and die
/// with the card object.
/// </para>
/// </summary>
public static class HandReveals
{
    // External ICard implementations have no engine object state or simulated copy.
    internal static readonly ConditionalWeakTable<ICard, List<HiddenZoneReveals.Grant>> Lists = new();

    /// <summary>Reveal <paramref name="cards"/> to every player until the
    /// returned scope is disposed (or each card leaves its hand).</summary>
    public static IDisposable RevealToAll(IEnumerable<ICard> cards) => HiddenZoneReveals.Show(cards, ZoneType.Hand);

    /// <summary>Let <paramref name="viewer"/> look at <paramref name="cards"/>
    /// until the returned scope is disposed (or each card leaves
    /// its hand). No other player sees them.</summary>
    public static IDisposable ShowTo(Player viewer, IEnumerable<ICard> cards)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        return HiddenZoneReveals.Show(cards, ZoneType.Hand, [viewer]);
    }

    /// <summary>A card whose text keeps it revealed: revealed to every player
    /// until it leaves the hand.</summary>
    public static void KeepRevealed(ICard card) => HiddenZoneReveals.Show([card], ZoneType.Hand);

    /// <summary>True when <paramref name="viewer"/> may see <paramref name="card"/>
    /// in its owner's hand: the owner always may; another player only under a
    /// live reveal or look that includes them.</summary>
    public static bool IsVisibleTo(ICard card, Player viewer)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(viewer);
        if (ReferenceEquals(card.Owner, viewer)) return true;
        return card.Zone == ZoneType.Hand && HiddenZoneReveals.GrantsSight(card, viewer);
    }

    /// <summary>True when a player other than the owner can currently see
    /// <paramref name="card"/> in its owner's hand.</summary>
    public static bool IsSeenByAnotherPlayer(ICard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        return card.Zone == ZoneType.Hand && HiddenZoneReveals.SeenByAnother(card);
    }
}

/// <summary>CR 701.20. A scoped reveal or private look follows the object in its original zone.</summary>
internal static class HiddenZoneReveals
{
    internal sealed class Grant(ZoneType zone, IReadOnlyCollection<Player>? viewers, Guid? resolving)
    {
        public IReadOnlyCollection<Player>? Viewers => viewers; // null shows the card to every player
        public bool Live(ICard card) => card.Zone == zone
            && (resolving is null || card.Owner?.Game?.Services.Stack.CurrentlyResolvingEntryId == resolving);
        public Grant ForCopy(IReadOnlyDictionary<Player, Player> players) =>
            new(zone, viewers?.Where(players.ContainsKey).Select(p => players[p]).ToArray(), resolving);
    }

    private sealed class Scope(List<(List<Grant> List, Grant Grant)> added) : IDisposable
    {
        public void Dispose()
        {
            foreach (var (list, grant) in added)
                lock (list) list.Remove(grant);
        }
    }

    private static List<Grant>? Read(ICard card) => card is Card concrete ? concrete.Reveals
        : HandReveals.Lists.TryGetValue(card, out var grants) ? grants : null;

    internal static IDisposable Show(IEnumerable<ICard> cards, ZoneType zone, IReadOnlyCollection<Player>? viewers = null, Guid? resolving = null)
    {
        ArgumentNullException.ThrowIfNull(cards);
        var added = new List<(List<Grant>, Grant)>();
        foreach (var card in cards)
        {
            if (card.Zone != zone) continue;
            var grant = new Grant(zone, viewers, resolving);
            var list = card is Card concrete ? concrete.RevealsToWrite : HandReveals.Lists.GetOrCreateValue(card);
            lock (list)
            {
                list.RemoveAll(g => !g.Live(card));
                list.Add(grant);
            }
            added.Add((list, grant));
        }
        return new Scope(added);
    }

    // A search or look may return the cards to its caller before the caller moves
    // them. The same stack entry owns the rest of that instruction.
    internal static void DuringInstruction(ICard card, ZoneType zone, Player owner, IReadOnlyList<Player>? viewers = null)
    {
        if (owner.Game?.Services.Stack.CurrentlyResolvingEntryId is { } entry)
            Show([card], zone, viewers, resolving: entry);
    }

    internal static bool HasGrants(ICard card) => Read(card) is { Count: > 0 };

    internal static bool GrantsSight(ICard card, Player viewer)
    {
        if (Read(card) is not { } grants) return false;
        lock (grants)
            foreach (var grant in grants)
                if (grant.Live(card)
                    && (grant.Viewers is null || grant.Viewers.Contains(viewer))) return true;
        return false;
    }

    internal static bool SeenByAnother(ICard card)
    {
        if (Read(card) is not { } grants) return false;
        lock (grants)
            return grants.Any(g => g.Live(card) && (g.Viewers is null || g.Viewers.Any(v => v != card.Owner)));
    }
}
