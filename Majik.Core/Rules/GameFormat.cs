namespace Majik.Core.Rules;

/// <summary>
/// The constructed format a game is played in (CR 100.2), Modern unless the
/// game says otherwise. Which cards a deck may hold is card data
/// (<see cref="CardData.CardEntity.LegalityIn"/>). How a deck is built is
/// the format's <see cref="DeckRules"/>, which <see cref="DeckValidator"/>
/// checks: the 60-card formats share one set, Commander (CR 903) has its own.
/// </summary>
public enum GameFormat
{
    Modern,
    Standard,
    Pioneer,
    Legacy,
    Vintage,
    Pauper,

    /// <summary>CR 903: 100 cards, one of each name, a commander and its
    /// colour identity.</summary>
    Commander,
}

/// <summary>
/// How a deck of a format is built. Data: <see cref="DeckValidator"/> reads it
/// and asks nowhere which format it is checking.
/// </summary>
/// <param name="MinimumCards">Smallest main deck (CR 100.2a, 903.5a).</param>
/// <param name="ExactSize">The main deck has exactly
/// <paramref name="MinimumCards"/> cards (CR 903.5a).</param>
/// <param name="SideboardMaximum">CR 100.4a. Not read for a format with a
/// commander, which has no sideboard (CR 903.5e) and at most one companion
/// outside the deck (CR 103.2b).</param>
/// <param name="CopyLimit">Cards of one English name, unless the card is a
/// basic land or says otherwise (CR 100.2a, 903.5b).</param>
/// <param name="HasCommander">The deck names one commander, or two that are
/// partners, and stays inside their colour identity (CR 903.3, 903.5c).</param>
public sealed record DeckRules(
    int MinimumCards, bool ExactSize, int SideboardMaximum, int CopyLimit, bool HasCommander)
{
    /// <summary>CR 100.2a, 100.4a.</summary>
    public static readonly DeckRules Constructed = new(
        DeckValidator.ConstructedMinimum, ExactSize: false, DeckValidator.SideboardMaximum,
        DeckValidator.CopyLimit, HasCommander: false);

    /// <summary>CR 903.5.</summary>
    public static readonly DeckRules Commander = new(
        MinimumCards: 100, ExactSize: true, SideboardMaximum: 0, CopyLimit: 1, HasCommander: true);
}

/// <summary>Whether a card may be in a deck of one format.</summary>
public enum CardLegality
{
    /// <summary>The card is not part of the format.</summary>
    NotLegal,

    Legal,

    /// <summary>One copy in main deck and sideboard together (Vintage).</summary>
    Restricted,

    /// <summary>No copy.</summary>
    Banned,
}

public static class GameFormats
{
    /// <summary>The format's name in Scryfall's <c>legalities</c>, the key of
    /// <see cref="CardData.CardEntity.Legalities"/>.</summary>
    public static string Key(this GameFormat format) => format switch
    {
        GameFormat.Modern => "modern",
        GameFormat.Standard => "standard",
        GameFormat.Pioneer => "pioneer",
        GameFormat.Legacy => "legacy",
        GameFormat.Vintage => "vintage",
        GameFormat.Pauper => "pauper",
        GameFormat.Commander => "commander",
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, null),
    };

    /// <summary>The deck rules of the format.</summary>
    public static DeckRules DeckRules(this GameFormat format) => format switch
    {
        GameFormat.Commander => Rules.DeckRules.Commander,
        _ => Rules.DeckRules.Constructed,
    };
}
