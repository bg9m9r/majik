using Majik.Core.Cards.Types;

namespace Majik.Core.CardData;

/// <summary>
/// Parses a Scryfall TypeLine string like "Legendary Creature — Human Wizard"
/// into our typed enums. Tokens left of the dash are types/supertypes; right
/// of the dash are subtypes. Every subtype printed in the card pool has a
/// <see cref="CardSubtype"/> value (guarded by a test over the embedded data);
/// a word with no value is still dropped. Printed words are separate subtypes
/// (CR 205.3m), so "Badger Mole" yields Badger and Mole; "Time Lord" is the
/// one subtype written as two words.
///
/// Both the em-dash (U+2014) and the ASCII "-" are accepted as separators —
/// the importer sometimes normalizes one way, sometimes the other.
///
/// </summary>
public static class TypeLineParser
{
    public sealed record ParsedTypeLine(
        IReadOnlyList<CardType> Types,
        IReadOnlyList<CardSupertype> Supertypes,
        IReadOnlyList<CardSubtype> Subtypes);

    public static ParsedTypeLine Parse(string typeLine)
    {
        if (string.IsNullOrWhiteSpace(typeLine))
        {
            return new ParsedTypeLine(
                Array.Empty<CardType>(),
                Array.Empty<CardSupertype>(),
                Array.Empty<CardSubtype>());
        }

        var split = typeLine.Split(new[] { " — ", " - " }, 2, StringSplitOptions.None);
        var leftTokens = split[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var rightTokens = split.Length > 1
            ? Effects.CreatureTypes.Subtypes(split[1])
            : [];

        var types = new List<CardType>();
        var supertypes = new List<CardSupertype>();
        foreach (var token in leftTokens)
        {
            if (Enum.TryParse<CardSupertype>(token, ignoreCase: true, out var st))
            {
                supertypes.Add(st);
            }
            else if (CardTypeWords.TryParse(token, out var ct))
            {
                types.Add(ct);
            }
        }

        var subtypes = new List<CardSubtype>();
        foreach (var rightToken in rightTokens)
        {
            // CR 205.3 — printed subtypes may carry an apostrophe, a hyphen or,
            // in "Time Lord", a space ("Urza's", "Power-Plant"); the enum names
            // drop them.
            var token = rightToken.Replace("'", "").Replace("’", "").Replace("-", "").Replace(" ", "");
            if (Enum.TryParse<CardSubtype>(token, ignoreCase: true, out var sub))
            {
                subtypes.Add(sub);
            }
        }

        return new ParsedTypeLine(types, supertypes, subtypes);
    }
}
