using Majik.Core.Zones;

namespace Majik.Core.Cards;

/// <summary>
/// CR 607.2a — which cards each object has exiled, for the linked ability that
/// says "cards exiled with this". Both ends are an <see cref="ObjectRef"/>: a
/// source that has changed zones is a new object (CR 400.7) and has exiled
/// nothing, and a card that has left exile is no longer one of them. Nothing
/// clears a link when either end moves.
///
/// <para>An ability of the source that resolves after it left names the object it
/// was an ability of, and reads that object's cards (CR 607.2a, 608.2h).</para>
///
/// <para>One per game (<see cref="Players.Player.ExileLinks"/>). A card's links
/// are in the relation of the card that exiled it.</para>
/// </summary>
internal sealed class ExileLinks
{
    // CR 707.7: the same object can acquire another set of linked abilities, even from
    // another copy of the same face. The printed set has the default stamp.
    private sealed record Link(ICard Card, ObjectRef Exiled, bool Imprinted, Layers.Timestamp CopyEffect);

    private readonly Dictionary<ObjectRef, List<Link>> _bySource = new();

    /// <summary>Link <paramref name="card"/>, as the object it is now, to
    /// <paramref name="source"/>. <paramref name="imprinted"/>: it is shown
    /// under the source (<see cref="Permanent.ImprintedCards"/>).</summary>
    public void Add(ObjectRef source, ICard card, bool imprinted, Layers.Timestamp copyEffect = default)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (!_bySource.TryGetValue(source, out var links)) _bySource[source] = links = new List<Link>();
        var exiled = ((Card)card).Ref;
        var index = links.FindIndex(l => l.Exiled == exiled && l.CopyEffect == copyEffect);
        if (index < 0) links.Add(new Link(card, exiled, imprinted, copyEffect));
        else if (imprinted) links[index] = links[index] with { Imprinted = true };
    }

    /// <summary>The cards exiled with <paramref name="source"/> that are still
    /// the objects it exiled, in the order exiled.</summary>
    public IReadOnlyList<ICard> Of(ObjectRef source, bool imprintedOnly = false, Layers.Timestamp? copyEffect = null)
    {
        if (!_bySource.TryGetValue(source, out var links)) return Array.Empty<ICard>();
        var cards = new List<ICard>(links.Count);
        foreach (var link in links)
        {
            if (copyEffect is { } origin && link.CopyEffect != origin) continue;
            if (imprintedOnly && !link.Imprinted) continue;
            if (IsStillThere(link)) cards.Add(link.Card);
        }

        return cards;
    }

    /// <summary>Take <paramref name="card"/> off the list of
    /// <paramref name="source"/> (Dauthi Voidwalker's void counter, removed).</summary>
    public void Remove(ObjectRef source, ICard card, Layers.Timestamp copyEffect = default)
    {
        if (_bySource.TryGetValue(source, out var links)) links.RemoveAll(l => l.CopyEffect == copyEffect && ReferenceEquals(l.Card, card));
    }

    /// <summary>Drop what can no longer be read: cards that have moved on, and
    /// every link of a source <paramref name="canBeNamed"/> rejects.</summary>
    public void Prune(Func<ObjectRef, bool> canBeNamed)
    {
        foreach (var (source, links) in _bySource.ToList())
        {
            links.RemoveAll(l => !IsStillThere(l));
            if (links.Count == 0 || !canBeNamed(source)) _bySource.Remove(source);
        }
    }

    /// <summary>The links of <paramref name="relation"/> for a simulated copy of
    /// its game, between the copy's cards. A copy's cards are the same objects
    /// by <see cref="ObjectRef"/>.</summary>
    public void CopyFrom(ExileLinks relation, IReadOnlyDictionary<Guid, ICard> cards)
    {
        foreach (var (source, links) in relation._bySource)
        {
            var copies = new List<Link>(links.Count);
            foreach (var link in links)
            {
                if (cards.TryGetValue(link.Exiled.CardId, out var card)) copies.Add(link with { Card = card });
            }

            if (copies.Count > 0) _bySource[source] = copies;
        }
    }

    private static bool IsStillThere(Link link) =>
        link.Card.Zone == ZoneType.Exile && ((Card)link.Card).Ref == link.Exiled;
}
