using Majik.Core.Cards;
using Majik.Core.Cards.Types;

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
        IReadOnlyList<CardSubtype> Subtypes, bool Token);

    private readonly IReadOnlyList<Alternative> _alternatives;

    private PermanentNoun(string text, IReadOnlyList<Alternative> alternatives)
    {
        Text = text;
        _alternatives = alternatives;
    }

    /// <summary>The noun as printed.</summary>
    public string Text { get; }

    public bool Matches(ICard card) => _alternatives.Any(a =>
        a.Supertypes.All(card.HasSupertype)
        && a.Types.All(t => CurrentTypes.HasType(card, t))
        && a.Subtypes.All(s => CurrentTypes.HasSubtype(card, s))
        && (!a.Token || card is Permanent { IsToken: true }));

    public bool Matches(Permanent permanent) => Matches((ICard)permanent);

    /// <summary>The noun <paramref name="text"/> says, or null when a word of
    /// it is no supertype, card type, subtype or "token".</summary>
    public static PermanentNoun? Parse(string text)
    {
        var alternatives = new List<Alternative>();
        foreach (var part in text.Split(" or ", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var supertypes = new List<CardSupertype>();
            var types = new List<CardType>();
            var subtypes = new List<CardSubtype>();
            var token = false;
            foreach (var word in part.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (word is "token" or "tokens") token = true;
                else if (Read(word, supertypes)) { }
                else if (Read(word, types) || (word.EndsWith('s') && Read(word[..^1], types))) { }
                else if (Read(word, subtypes) || (word.EndsWith('s') && Read(word[..^1], subtypes))) { }
                else return null;
            }
            alternatives.Add(new Alternative(supertypes, types, subtypes, token));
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
