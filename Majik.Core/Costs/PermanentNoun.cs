using Majik.Core.Cards;
using System.Text.RegularExpressions;
using Majik.Core.Cards.Types;
using Majik.Core.ValueObjects;
using Majik.Core.Targeting;

namespace Majik.Core.Costs;

/// <summary>
/// The printed noun of a cost or condition ("Blood tokens", "artifact or
/// creature", "Eldrazi Scions", "legendary creature"), read into what an object
/// must be. Alternatives are joined by "or"; every word of one alternative
/// must hold. Read from the layers (CR 613) when it is asked.
/// </summary>
public sealed class PermanentNoun
{
    private sealed record Alternative(
        IReadOnlyList<CardSupertype> Supertypes, IReadOnlyList<CardType> Types,
        IReadOnlyList<CardSubtype> Subtypes, bool Token, IReadOnlyList<ManaColor> Colors);

    private readonly IReadOnlyList<Alternative> _alternatives;

    private PermanentNoun(string text, IReadOnlyList<Alternative> alternatives)
    {
        Text = text;
        _alternatives = alternatives;
    }

    /// <summary>The noun as printed.</summary>
    public string Text { get; }

    internal ObjectFilter ToFilter() => _alternatives.Select(ToFilter).Aggregate((a, b) => a | b);

    private static ObjectFilter ToFilter(Alternative alternative)
    {
        var filters = alternative.Supertypes.Select(ObjectFilter.Is)
            .Concat(alternative.Types.Select(ObjectFilter.Is))
            .Concat(alternative.Subtypes.Select(ObjectFilter.Is))
            .Concat(alternative.Colors.Select(ObjectFilter.Is));
        var basis = alternative.Token ? ObjectFilter.Token : ObjectFilter.Any;
        return filters.Aggregate(basis, (a, b) => a & b);
    }

    public bool Matches(ICard card) => _alternatives.Any(a =>
        a.Supertypes.All(card.HasSupertype)
        && a.Types.All(t => CurrentTypes.HasType(card, t))
        && a.Subtypes.All(s => CurrentTypes.HasSubtype(card, s))
        && (!a.Token || card is Permanent { IsToken: true })
        && a.Colors.All(CardColors.GetColors(card).Contains));

    public bool Matches(Permanent permanent) => Matches((ICard)permanent);

    // "white and/or blue creatures": a creature of either color (or both).
    private static readonly Regex EitherColor = new(
        @"^(?<a>white|blue|black|red|green) and/or (?<b>white|blue|black|red|green) (?<noun>.+)$", RegexOptions.Compiled);

    /// <summary>The noun <paramref name="text"/> says, or null when a word of
    /// it is no color, supertype, card type, subtype or "token".</summary>
    public static PermanentNoun? Parse(string text)
    {
        var alternatives = new List<Alternative>();
        var phrases = EitherColor.Match(text) is { Success: true } either
            ? [$"{either.Groups["a"].Value} {either.Groups["noun"].Value}", $"{either.Groups["b"].Value} {either.Groups["noun"].Value}"]
            : text.Split(" or ", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in phrases)
        {
            var colors = new List<ManaColor>();
            var supertypes = new List<CardSupertype>();
            var types = new List<CardType>();
            var subtypes = new List<CardSubtype>();
            var token = false;
            foreach (var word in part.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (word is "token" or "tokens") token = true;
                else if (word is "white" or "blue" or "black" or "red" or "green") Read(word, colors);
                else if (Read(word, supertypes)) { }
                else if (Read(word, types) || (word.EndsWith('s') && Read(word[..^1], types))) { }
                else if (Read(word, subtypes) || (word.EndsWith('s') && Read(word[..^1], subtypes))) { }
                else return null;
            }
            alternatives.Add(new Alternative(supertypes, types, subtypes, token, colors));
        }
        return alternatives.Count == 0 ? null : new PermanentNoun(text, alternatives);
    }

    private static bool Read<T>(string word, List<T> into) where T : struct, Enum
    {
        if (!word.All(char.IsLetter) || !Enum.TryParse<T>(word, ignoreCase: true, out var value)) return false;
        into.Add(value);
        return true;
    }
}
