using Majik.Core.Cards.Types;
using Majik.Core.Definitions;
using Majik.Core.Targeting;
using Majik.Core.ValueObjects;

namespace Majik.Core.CardText.Families;

/// <summary>
/// A group of permanents an effect acts on, picked as it resolves and no others (CR 611.2c): "creatures you control",
/// "other creatures you control", "attacking creatures", "red creatures you control", "Saproling creatures", "creature tokens
/// you control", "all creatures". The words are an optional "other", at most one of "attacking", a colour, "artifact", "snow"
/// or "legendary", an optional subtype, "creatures" or "creature tokens", and an optional "you control"; "all creatures" is every
/// creature. A group is plural, so its verb is "get" and "gain".
/// </summary>
public sealed class AffectedGroupFamily : INodeFamily<Affected.Each>
{
    private static readonly string[] Colors = ["white", "blue", "black", "red", "green"];

    public string Id => "affected.group";

    public NodeKind Kind => NodeKind.Filter;

    public Type NodeType => typeof(Affected.Each);

    public FamilyInfo Info { get; } = new()
    {
        Rules = ["CR 611.2c", "CR 109.5", "CR 205.3m", "CR 111.1"],
        Item = SliceInfo.Item,
        Form = ProofForm.PerCardGames,
    };

    public Affected.Each? Read(Phrase phrase, IGrammar grammar)
    {
        var parts = phrase.Text.Split(" with ", 2, StringSplitOptions.None);
        ObjectFilter? restriction = null;
        if (parts.Length == 2)
        {
            var condition = parts[1];
            if (condition == "counters on them") restriction = ObjectFilter.HasCounters();
            else if (!condition.StartsWith("protection from ", StringComparison.Ordinal)
                && grammar.Read<Layers.AbilityDef.Keyword>(NodeKind.Keyword, phrase with { Text = condition }) is not null)
                restriction = ObjectFilter.HasKeyword(condition);
            else return null;
        }
        var words = parts[0].Split(' ');
        if (words.Length == 2 && Eq(words[0], "all") && words[1] == "creatures")
            return new Affected.Each(Selector.Permanents(restriction is null
                ? ObjectFilter.Is(CardType.Creature) : ObjectFilter.Is(CardType.Creature) & restriction));

        var i = 0;
        ObjectFilter? filter = null;
        var other = false;
        if (Eq(words[i], "other")) { other = true; i++; }
        ObjectFilter? mod = i < words.Length ? Modifier(i == 0 ? SliceInfo.Lower(words[i]) : words[i]) : null;
        if (mod is not null) i++;
        ObjectFilter? subtype = null;
        if (i < words.Length - 1 && Enum.TryParse<CardSubtype>(words[i], ignoreCase: false, out var sub) && sub.ToString() == words[i] && char.IsUpper(words[i][0]))
        {
            subtype = ObjectFilter.Is(sub);
            i++;
        }

        if (i >= words.Length) return null;
        var token = false;
        var permanents = Eq(words[i], "permanents");
        if (permanents || words[i] == "creatures") i++;
        else if (i + 1 < words.Length && words[i] == "creature" && words[i + 1] == "tokens") { token = true; i += 2; }
        else if (i == 0 && Eq(words[i], "creatures")) i++;
        else return null;

        var mine = false;
        if (i + 2 == words.Length && words[i] == "you" && words[i + 1] == "control") { mine = true; i += 2; }
        if (i != words.Length) return null;
        // "creatures" alone says no group ("all creatures" does), and neither does "other creatures".
        if (!mine && mod is null && subtype is null && !token && !other) return null;

        filter = permanents ? ObjectFilter.Any : ObjectFilter.Is(CardType.Creature);
        if (mod is not null) filter &= mod;
        if (subtype is not null) filter &= subtype;
        if (token) filter &= ObjectFilter.Token;
        if (mine) filter &= ObjectFilter.YouControl;
        if (other) filter &= ObjectFilter.Other;
        if (restriction is not null) filter &= restriction;
        return new Affected.Each(Selector.Permanents(filter));
    }

    private static bool Eq(string word, string expected) => string.Equals(word, expected, StringComparison.OrdinalIgnoreCase);

    private static ObjectFilter? Modifier(string word)
    {
        if (word == "attacking") return ObjectFilter.Attacking;
        if (word == "artifact") return ObjectFilter.Is(CardType.Artifact);
        if (word == "snow") return ObjectFilter.Is(CardSupertype.Snow);
        if (word == "legendary") return ObjectFilter.Is(CardSupertype.Legendary);
        return Colors.Contains(word) ? ObjectFilter.Is(Enum.Parse<ManaColor>(word, ignoreCase: true)) : null;
    }

    public string Render(Affected.Each node, IRenderer renderer)
    {
        var filter = ((ZoneSelector)node.Filter).Filter;
        bool other = false, mine = false, token = false, permanents = false;
        string? mod = null, subtype = null, restriction = null;
        foreach (var term in Terms(filter))
        {
            switch (term)
            {
                case ObjectFilter.WithCounters { Kind: null }: restriction = "with counters on them"; break;
                case ObjectFilter.WithKeyword k: restriction = $"with {k.Keyword}"; break;
                case ObjectFilter.AnyObject: permanents = true; break;
                case ObjectFilter.NotTheSource: other = true; break;
                case ObjectFilter.ControlledByYou: mine = true; break;
                case ObjectFilter.IsAToken: token = true; break;
                case ObjectFilter.IsAttackingNow: mod = "attacking"; break;
                case ObjectFilter.HasCardType { Type: CardType.Artifact }: mod = "artifact"; break;
                case ObjectFilter.HasCardSupertype s: mod = s.Supertype.ToString().ToLowerInvariant(); break;
                case ObjectFilter.HasColor c: mod = c.Color.ToString().ToLowerInvariant(); break;
                case ObjectFilter.HasCardSubtype s: subtype = s.Subtype.ToString(); break;
                case ObjectFilter.HasCardType { Type: CardType.Creature }: break;
                default: throw new InvalidOperationException($"{term.GetType().Name} is not a group this family reads.");
            }
        }

        if (!other && !mine && !token && mod is null && subtype is null) return restriction is null ? "all creatures" : $"all creatures {restriction}";
        return string.Join(' ', new[]
        {
            other ? "other" : null, mod, subtype, permanents ? "permanents" : token ? "creature tokens" : "creatures",
            mine ? "you control" : null, restriction,
        }.Where(w => w is not null));
    }

    private static IEnumerable<ObjectFilter> Terms(ObjectFilter filter) =>
        filter is ObjectFilter.And and ? Terms(and.A).Concat(Terms(and.B)) : [filter];
}
