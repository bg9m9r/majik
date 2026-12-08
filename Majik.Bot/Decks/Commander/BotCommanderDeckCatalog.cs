using Majik.Core.CardData;

namespace Majik.Bot.Decks.Commander;

/// <summary>
/// The bot's built-in Commander decks (CR 903), beside the 60-card lists of
/// <see cref="BotDeckCatalog"/>: those are read by the bot's Modern models,
/// the full-game gate and the audits, none of which plays Commander yet.
/// </summary>
public static class BotCommanderDeckCatalog
{
    /// <summary>Every list, playable in full or not.</summary>
    public static IReadOnlyList<BotCommanderDeck> All { get; } =
    [
        AureliaAggroDeck.Deck,
        TasigurValueDeck.Deck,
    ];

    /// <summary>
    /// The decks a player can be offered: legal in Commander with every card
    /// one a game plays (#4884). A Commander deck is exactly 100 cards (CR
    /// 903.5a), so one refused card leaves the whole deck out until it is
    /// proved. Computed once, against the embedded card pool, for a table of
    /// two; for a larger one ask <see cref="BotCommanderDeck.Problems(ICardRepository, int)"/>.
    /// </summary>
    public static IReadOnlyList<BotCommanderDeck> Available => Offered.Value;

    private static readonly Lazy<IReadOnlyList<BotCommanderDeck>> Offered = new(
        () => All.Where(d => d.Problems(EmbeddedCardRepository.Shared).Count == 0).ToList(),
        LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>The deck of this name.</summary>
    /// <exception cref="ArgumentException">No such deck.</exception>
    public static BotCommanderDeck Get(string name) =>
        All.FirstOrDefault(d => d.Name == name)
        ?? throw new ArgumentException($"Unknown bot Commander deck: {name}", nameof(name));
}
