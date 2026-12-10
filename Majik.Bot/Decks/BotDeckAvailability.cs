using System.Collections.Concurrent;
using Majik.Core.Api;
using Majik.Core.CardData;
using Majik.Core.Rules;

namespace Majik.Bot.Decks;

/// <summary>
/// What is left of a built-in deck once the cards a game refuses are taken
/// out (#4886; owner decision #4884: a card is refused until every printed
/// line is proved in a real game, and the shipped decks shrink until their
/// cards are proved). The deck list itself does not
/// change. A deck with fewer playable main-deck cards than a Constructed deck
/// needs (CR 100.2a) is not available: a client lists it as such and does not
/// start a game with it.
/// </summary>
/// <param name="Archetype">The deck's name in <see cref="BotDeckCatalog"/>.</param>
/// <param name="MainDeckCards">The copies in the main deck.</param>
/// <param name="PlayableCards">The copies a game does not refuse.</param>
/// <param name="Refused">The main-deck cards a game refuses, by name.</param>
public sealed record BotDeckAvailability(
    string Archetype,
    int MainDeckCards,
    int PlayableCards,
    IReadOnlyList<BotDeckAvailability.RefusedCard> Refused)
{
    /// <summary>A refused card of the main deck.</summary>
    /// <param name="Name">The card as the list names it.</param>
    /// <param name="Copies">Its copies in the main deck.</param>
    /// <param name="Reason">The full reason.</param>
    /// <param name="NotProved">True when the card is refused only because a
    /// printed line is not proved in a real game, or, at a table of three or
    /// more, not proved at three seats (#4817).</param>
    public sealed record RefusedCard(string Name, int Copies, string Reason, bool NotProved);

    /// <summary>CR 100.2a — whether enough of the main deck is playable to play the deck.</summary>
    public bool IsAvailable => PlayableCards >= DeckValidator.ConstructedMinimum;

    private static readonly ConcurrentDictionary<string, BotDeckAvailability> Shared = new(StringComparer.Ordinal);

    /// <summary>The deck against the embedded card pool, computed once.</summary>
    /// <exception cref="ArgumentException">Unknown archetype.</exception>
    public static BotDeckAvailability Of(string archetype) =>
        Shared.GetOrAdd(archetype, static a => Of(a, EmbeddedCardRepository.Shared));

    /// <summary>The deck against <paramref name="cards"/>.</summary>
    /// <exception cref="ArgumentException">Unknown archetype.</exception>
    public static BotDeckAvailability Of(string archetype, ICardRepository cards) => Of(archetype, cards, seats: 2);

    /// <summary>The deck against <paramref name="cards"/> at a table of
    /// <paramref name="seats"/> seats: at three or more a game also refuses a
    /// card with a line that names opponents and has no three-seat proof
    /// (#4817, <see cref="ThreeSeatProofs"/>).</summary>
    /// <exception cref="ArgumentException">Unknown archetype.</exception>
    public static BotDeckAvailability Of(string archetype, ICardRepository cards, int seats)
    {
        ArgumentNullException.ThrowIfNull(cards);
        var main = BotDeckCatalog.Get(archetype);
        var copies = main.GroupBy(n => n, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        // The cards a game refuses as it builds them, one answer for each name the list holds.
        var refused = CardPlayability.RefusedIn(copies.Keys, cards, seats)
            .Select(r => new RefusedCard(r.Name, copies[r.Name], r.Reason,
                CardImplementation.NotProved(r.Name)?.Reason == r.Reason || ThreeSeatProofs.RefusalOf(r.Name)?.Reason == r.Reason))
            .ToList();
        return new BotDeckAvailability(archetype, main.Count, main.Count - refused.Sum(r => r.Copies), refused);
    }
}
