using Majik.Core.Rules;

namespace Majik.Core.CardData;

/// <summary>
/// Which cards the pool holds (owner decision 2026-12-10, #5428): a card is in
/// the pool when at least one supported format lets it into a deck, that is
/// when its legality there is legal or restricted. A card every supported
/// format bans or does not have is left out (Conspiracy, ante and dexterity
/// cards, CR 308, 905). A card banned in one format and legal in another stays.
/// The rule is stated here once: the seed exporter applies it to what Scryfall
/// reports, and a guard test holds the shipped seed to it. The loader keeps no
/// second copy.
/// </summary>
public static class CardPoolRule
{
    /// <summary>The formats whose cards the pool holds: every
    /// <see cref="GameFormat"/>, so a format added there widens the pool.</summary>
    public static IReadOnlyList<string> SupportedFormatKeys { get; } =
        Enum.GetValues<GameFormat>().Select(f => f.Key()).ToArray();

    /// <summary>True when the card, with these legalities by Scryfall format
    /// key, is in the pool.</summary>
    public static bool Keeps(IReadOnlyDictionary<string, string>? legalities) =>
        legalities is not null
        && SupportedFormatKeys.Any(key =>
            legalities.TryGetValue(key, out var status) && status is "legal" or "restricted");
}
