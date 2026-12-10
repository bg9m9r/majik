using System.Collections.Frozen;
using System.Text.RegularExpressions;
using Majik.Core.Cards.Types;
using Majik.Core.Targeting;

namespace Majik.Core.CardText.Families;

/// <summary>
/// A noun phrase that picks permanents by type, subtype or "token", as a cost names them: "a creature", "another artifact",
/// "a Goblin", "another creature or planeswalker", "another nonland permanent" (CR 205, 111.1). "Another" is the
/// filter's other-than-source term (CR 115.1 for targets, 701.21a for a sacrifice). The article follows the first word
/// ("a Goblin", "an artifact"); the second alternative of "or" takes none.
/// </summary>
public sealed partial class PermanentNounFamily : INodeFamily<ObjectFilter>
{
    [GeneratedRegex(@"^(?<article>an?|another) (?<words>[A-Za-z]+(?: or [A-Za-z]+)*(?: permanent)?)$")]
    private static partial Regex Printed();

    private static readonly System.Collections.Frozen.FrozenDictionary<string, CardType> Types = new Dictionary<string, CardType>
    {
        ["creature"] = CardType.Creature, ["artifact"] = CardType.Artifact, ["enchantment"] = CardType.Enchantment,
        ["land"] = CardType.Land, ["planeswalker"] = CardType.Planeswalker,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    public string Id => "filter.permanent-noun";

    public NodeKind Kind => NodeKind.Filter;

    public Type NodeType => typeof(ObjectFilter);

    public FamilyInfo Info { get; } = new()
    {
        Rules = ["CR 205.2a", "CR 205.3", "CR 111.1", "CR 115.1"],
        Item = SliceInfo.Item,
        Form = ProofForm.PerCardGames,
    };

    public ObjectFilter? Read(Phrase phrase, IGrammar grammar)
    {
        if (Printed().Match(phrase.Text) is not { Success: true } m) return null;
        var article = m.Groups["article"].Value;
        var words = m.Groups["words"].Value;
        ObjectFilter? picked = null;
        var first = true;
        foreach (var alternative in words.Split(" or "))
        {
            if (Alternative(alternative) is not { } filter) return null;
            if (first && article != "another" && article != SliceInfo.Article(alternative)) return null;
            first = false;
            picked = picked is null ? filter : picked | filter;
        }

        return article == "another" ? picked! & ObjectFilter.Other : picked;
    }

    private static ObjectFilter? Alternative(string word)
    {
        if (Types.TryGetValue(word, out var type)) return ObjectFilter.Is(type);
        if (word == "token") return ObjectFilter.Token;
        if (word == "nonland permanent") return !ObjectFilter.Is(CardType.Land);
        return Enum.TryParse<CardSubtype>(word, ignoreCase: false, out var subtype) && subtype.ToString() == word && char.IsUpper(word[0])
            ? ObjectFilter.Is(subtype)
            : null;
    }

    public string Render(ObjectFilter node, IRenderer renderer)
    {
        var other = node is ObjectFilter.And { B: ObjectFilter.NotTheSource } and;
        var alternatives = Alternatives(other ? ((ObjectFilter.And)node).A : node);
        var text = string.Join(" or ", alternatives);
        return other ? $"another {text}" : $"{SliceInfo.Article(alternatives[0])} {text}";
    }

    private static List<string> Alternatives(ObjectFilter node) => node switch
    {
        ObjectFilter.Or or => [.. Alternatives(or.A), .. Alternatives(or.B)],
        ObjectFilter.HasCardType t => [t.Type.ToString().ToLowerInvariant()],
        ObjectFilter.HasCardSubtype s => [s.Subtype.ToString()],
        ObjectFilter.IsAToken => ["token"],
        ObjectFilter.Not { A: ObjectFilter.HasCardType { Type: CardType.Land } } => ["nonland permanent"],
        _ => throw new InvalidOperationException($"{node.GetType().Name} is not a noun phrase this family reads."),
    };
}
