using Majik.Core.Api;
using Majik.Core.CardData;
using Majik.Core.Rules;

namespace Majik.Bot.Decks.Commander;

/// <summary>
/// A built-in Commander deck for the bot (CR 903.5): its commander and the
/// other 99 cards, by name. Singleton apart from basic lands (CR 903.5b), so
/// a list names a card once for each copy, like the 60-card lists of
/// <see cref="BotDeckCatalog"/>.
/// </summary>
/// <param name="Name">The deck's key in <see cref="BotCommanderDeckCatalog"/>
/// and in the name of its validation table.</param>
/// <param name="DisplayName">The name a client shows.</param>
/// <param name="Plan">How the deck means to win, in one sentence.</param>
/// <param name="Commanders">The commander, or a partner pair (CR 702.124).</param>
/// <param name="Cards">The rest of the deck, one name for each copy.</param>
public sealed record BotCommanderDeck(
    string Name,
    string DisplayName,
    string Plan,
    IReadOnlyList<string> Commanders,
    IReadOnlyList<string> Cards)
{
    /// <summary>The whole deck as a deck list: the commanders marked, then
    /// each other card with its copies.</summary>
    public IReadOnlyList<DeckListEntry> List =>
        Commanders.Select(c => new DeckListEntry(c, 1, IsCommander: true))
            .Concat(Cards.GroupBy(c => c, StringComparer.Ordinal).Select(g => new DeckListEntry(g.Key, g.Count())))
            .ToList();

    /// <summary>Every distinct card of the deck, commanders first, the rest by name.</summary>
    public IReadOnlyList<string> DistinctCards =>
        Commanders.Concat(Cards.Distinct(StringComparer.Ordinal).OrderBy(c => c, StringComparer.Ordinal))
            .Distinct(StringComparer.Ordinal).ToList();

    /// <summary>
    /// What stops the deck from being played: the rules of the format
    /// (CR 903.4 and 903.5: 100 cards, one copy, the commander's colour
    /// identity, the banned list) and the cards a game refuses (#4884: a card
    /// is refused until every printed line is proved in a real game). Empty
    /// when the deck can be offered at a table of two.
    /// </summary>
    public IReadOnlyList<DeckProblem> Problems(ICardRepository cards) => Problems(cards, seats: 2);

    /// <summary><see cref="Problems(ICardRepository)"/> at a table of
    /// <paramref name="seats"/> seats: at three or more a game also refuses a
    /// card with a line that names opponents and has no three-seat proof
    /// (#4817, <see cref="ThreeSeatProofs"/>).</summary>
    public IReadOnlyList<DeckProblem> Problems(ICardRepository cards, int seats)
    {
        ArgumentNullException.ThrowIfNull(cards);
        return DeckCheck.Problems(List, [], GameFormat.Commander, cards, seats);
    }
}
