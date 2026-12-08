using Majik.Core.CardData;
using Majik.Core.Rules;

namespace Majik.Core.Api;

/// <summary>
/// The deck check a client runs before it builds a game: the deck rules and
/// legality of the game's format (<see cref="DeckValidator"/>), and the cards
/// a game would refuse to cast or play (<see cref="CardPlayability"/>).
/// <c>GameFacade.Create</c> checks no deck itself, so a test or a scenario can
/// deal any cards.
/// </summary>
public static class DeckCheck
{
    /// <summary>Everything that refuses the deck in <paramref name="format"/>
    /// in a game of two players; empty when it may be played.</summary>
    public static IReadOnlyList<DeckProblem> Problems(
        IReadOnlyList<DeckListEntry> mainboard,
        IReadOnlyList<DeckListEntry> sideboard,
        GameFormat format,
        ICardRepository cards) =>
        Problems(mainboard, sideboard, format, cards, seats: 2);

    /// <summary>
    /// Everything that refuses the deck in <paramref name="format"/> in a game
    /// of <paramref name="seats"/> seats; empty when it may be played. At
    /// three or more seats a card with a line that names opponents and has no
    /// three-seat proof is refused as well (#4817, owner decision #4885): a
    /// <see cref="DeckProblemKind.NotPlayable"/> problem whose message says
    /// so. A deck is checked for the game it will be played in.
    /// </summary>
    public static IReadOnlyList<DeckProblem> Problems(
        IReadOnlyList<DeckListEntry> mainboard,
        IReadOnlyList<DeckListEntry> sideboard,
        GameFormat format,
        ICardRepository cards,
        int seats)
    {
        var problems = DeckValidator.Check(mainboard, sideboard, format, cards).ToList();

        var implemented = new List<string>();
        var names = mainboard.Concat(sideboard)
            .Select(e => cards.GetByName(e.Name)?.Name).OfType<string>()
            .Distinct(StringComparer.Ordinal);
        foreach (var name in names)
        {
            // The pool's flag is not the verdict (#4937): a card with no
            // definition that is proved from its text alone is refused by no
            // rule, so it is judged below as a game builds it, like the rest.
            if (cards.IsImplemented(name) || CardImplementation.RefusalOf(name) is null) implemented.Add(name);
            else problems.Add(new DeckProblem(DeckProblemKind.NotImplemented, name, $"not implemented: {name}"));
        }

        // #4156 — a card a game would refuse as built (an Aura, a vanilla
        // shell, a spell with no definition) though its name is implemented.
        foreach (var (name, reason) in CardPlayability.NotPlayableIn(implemented, cards, seats))
        {
            problems.Add(new DeckProblem(DeckProblemKind.NotPlayable, name, $"not playable: {reason}"));
        }

        return problems;
    }
}
