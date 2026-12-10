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
    [GeneratedRegex(@"^(?<article>an?|another) (?<status>untapped |tapped )?(?<words>[A-Za-z]+(?: or [A-Za-z]+)*(?: permanent)?)(?: with (?<keyword>flying|reach|defender|trample|haste|deathtouch|lifelink|vigilance|menace|shadow|fear|intimidate|shroud|hexproof|indestructible|first strike|double strike|infect|wither))?$")]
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
        Form = ProofForm.Scenarios,
        Exclusions = [new ScenarioExclusion(Scenario.Replacement, "CR 205.2a, 614.1: a noun that names permanents is a description of objects, not an event; no replacement effect applies to it")],
    };

    public ObjectFilter? Read(Phrase phrase, IGrammar grammar)
    {
        if (Printed().Match(phrase.Text) is not { Success: true } m) return null;
        var article = m.Groups["article"].Value;
        var words = m.Groups["words"].Value;
        var status = m.Groups["status"].Success ? m.Groups["status"].Value.Trim() : null;
        var keyword = m.Groups["keyword"].Success ? m.Groups["keyword"].Value : null;
        ObjectFilter? picked = null;
        var first = true;
        foreach (var alternative in words.Split(" or "))
        {
            if (Alternative(alternative) is not { } filter) return null;
            if (first && article != "another" && article != SliceInfo.Article(status ?? alternative)) return null;
            first = false;
            picked = picked is null ? filter : picked | filter;
        }

        // "an untapped creature or Vehicle": the status is a word of the first alternative only, so a list takes none.
        if ((status is not null || keyword is not null) && words.Contains(" or ", StringComparison.Ordinal)) return null;
        if (status is not null) picked = picked! & (status == "tapped" ? ObjectFilter.Tapped : !ObjectFilter.Tapped);
        if (keyword is not null) picked = picked! & ObjectFilter.HasKeyword(keyword);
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
        var other = node is ObjectFilter.And { B: ObjectFilter.NotTheSource };
        var rest = other ? ((ObjectFilter.And)node).A : node;
        string? keyword = null, status = null;
        if (rest is ObjectFilter.And { B: ObjectFilter.WithKeyword with } withKeyword) { keyword = with.Keyword; rest = withKeyword.A; }
        if (rest is ObjectFilter.And { B: ObjectFilter.IsTappedNow } tapped) { status = "tapped"; rest = tapped.A; }
        else if (rest is ObjectFilter.And { B: ObjectFilter.Not { A: ObjectFilter.IsTappedNow } } untapped) { status = "untapped"; rest = untapped.A; }
        var alternatives = Alternatives(rest);
        var text = string.Join(" or ", alternatives);
        if (status is not null) text = $"{status} {text}";
        if (keyword is not null) text += $" with {keyword}";
        return other ? $"another {text}" : $"{SliceInfo.Article(status ?? alternatives[0])} {text}";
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
