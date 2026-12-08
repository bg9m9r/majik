using System.Collections.Concurrent;
using Majik.Core.Api;
using Majik.Core.CardData;
using Majik.Core.Rules;

namespace Majik.Bot.Decks;

/// <summary>
/// What is left of a built-in deck once the cards a game refuses are taken
/// out (#4886; owner decision #4884: a card with a definition is refused
/// until every printed line is proved in a real game, and the shipped decks
/// shrink until their cards are proved). The deck list itself does not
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
    /// <param name="NotProved">True when the card has a definition and is
    /// refused only because a printed line is not proved in a real game.</param>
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
    public static BotDeckAvailability Of(string archetype, ICardRepository cards)
    {
        ArgumentNullException.ThrowIfNull(cards);
        var main = BotDeckCatalog.Get(archetype);
        var copies = main.GroupBy(n => n, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var reasons = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in copies.Keys)
        {
            if (cards.GetByName(name) is null) reasons[name] = $"{name} is not in the card data.";
            else if (!cards.IsImplemented(cards.GetByName(name)!.Name))
                reasons[name] = CardImplementation.IsPlayable(name, out var why) || why is null ? $"{name} is not implemented." : why;
        }
        // The cards a game refuses as it builds them, under the names the deck check answers with.
        var byCardName = copies.Keys.Where(n => !reasons.ContainsKey(n))
            .ToLookup(n => cards.GetByName(n)!.Name, StringComparer.Ordinal);
        foreach (var (cardName, reason) in CardPlayability.NotPlayableIn(copies.Keys.Where(n => !reasons.ContainsKey(n)).ToList(), cards))
        {
            foreach (var listed in byCardName[cardName].DefaultIfEmpty(cardName))
            {
                if (copies.ContainsKey(listed)) reasons[listed] = reason;
            }
        }
        var refused = reasons.OrderBy(r => r.Key, StringComparer.Ordinal)
            .Select(r => new RefusedCard(r.Key, copies[r.Key], r.Value, CardImplementation.NotProved(r.Key)?.Reason == r.Value))
            .ToList();
        return new BotDeckAvailability(archetype, main.Count, main.Count - refused.Sum(r => r.Copies), refused);
    }
}
