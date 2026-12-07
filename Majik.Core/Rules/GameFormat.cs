namespace Majik.Core.Rules;

/// <summary>
/// The constructed format a game is played in (CR 100.2), Modern unless the
/// game says otherwise. Which cards a deck may hold is card data
/// (<see cref="CardData.CardEntity.LegalityIn"/>). These formats share the
/// deck rules <see cref="DeckValidator"/> checks. Commander (CR 903) has its
/// own, and changes how a game starts: <see cref="GameFormats.Rules"/>.
/// </summary>
public enum GameFormat
{
    Modern,
    Standard,
    Pioneer,
    Legacy,
    Vintage,
    Pauper,

    /// <summary>CR 903 — the Commander variant, for two or more players.</summary>
    Commander,
}

/// <summary>
/// What a format changes about a game, read in one place
/// (<see cref="GameFormats.Rules"/>) by whatever builds or runs one.
/// </summary>
/// <param name="StartingLife">CR 103.4 — each player's starting life total.</param>
/// <param name="HasCommanders">CR 903.3 — whether each deck has a commander,
/// which starts the game in the command zone (CR 903.6).</param>
public sealed record FormatRules(int StartingLife, bool HasCommanders);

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

    private static readonly FormatRules Constructed = new(StartingLife: 20, HasCommanders: false);

    // CR 903.7 (and 103.4c) — 40 life; CR 903.3 — a commander.
    private static readonly FormatRules CommanderRules = new(StartingLife: 40, HasCommanders: true);

    /// <summary>How a game of <paramref name="format"/> differs from another:
    /// the one place that knows.</summary>
    public static FormatRules Rules(this GameFormat format) =>
        format == GameFormat.Commander ? CommanderRules : Constructed;
}
