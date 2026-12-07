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
    /// <summary>Everything that refuses the deck in <paramref name="format"/>;
    /// empty when it may be played.</summary>
    public static IReadOnlyList<DeckProblem> Problems(
        IReadOnlyList<DeckListEntry> mainboard,
        IReadOnlyList<DeckListEntry> sideboard,
        GameFormat format,
        ICardRepository cards)
    {
        var problems = DeckValidator.Check(mainboard, sideboard, format, cards).ToList();

        var implemented = new List<string>();
        var names = mainboard.Concat(sideboard)
            .Select(e => cards.GetByName(e.Name)?.Name).OfType<string>()
            .Distinct(StringComparer.Ordinal);
        foreach (var name in names)
        {
            if (cards.IsImplemented(name)) implemented.Add(name);
            else problems.Add(new DeckProblem(DeckProblemKind.NotImplemented, name, $"not implemented: {name}"));
        }

        // #4156 — a card a game would refuse as built (an Aura, a vanilla
        // shell, a spell with no definition) though its name is implemented.
        foreach (var (name, reason) in CardPlayability.NotPlayableIn(implemented, cards))
        {
            problems.Add(new DeckProblem(DeckProblemKind.NotPlayable, name, $"not playable: {reason}"));
        }

        return problems;
    }
}
