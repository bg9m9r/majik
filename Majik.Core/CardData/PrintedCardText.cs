namespace Majik.Core.CardData;

/// <summary>
/// A card's printed (oracle) text from the card data, for code that builds a
/// card's behaviour outside a cast and must say or ask exactly what the card
/// prints (#3952: a counter-unless amount, what an optional payment buys).
/// The embedded pool is loaded once, on first use.
/// </summary>
public static class PrintedCardText
{
    private static readonly Lazy<EmbeddedCardRepository> Cards = new(() => EmbeddedCardRepository.Shared);

    /// <summary>The printed text of <paramref name="cardName"/>; throws when the card is not in the card data.</summary>
    public static string Of(string cardName) =>
        Cards.Value.GetByName(cardName)?.OracleText
        ?? throw new InvalidOperationException($"{cardName} is not in the card data");
}
