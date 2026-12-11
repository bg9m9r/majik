using System.Collections.Frozen;
using Majik.Core.Cards.Types;
using Majik.Core.Definitions;
using Majik.Core.Targeting;
using Majik.Core.ValueObjects;

namespace Majik.Core.CardText.Families;

/// <summary>
/// A group of permanents an effect acts on, picked as it resolves and no others (CR 611.2c): "creatures you control",
/// "other creatures you control", "attacking creatures", "red creatures you control", "Saproling creatures", "creature tokens
/// you control", "all creatures"; the plural of a creature type ("Dragons you control", "Goblins and Orcs you control", "all
/// Zombies", "attacking Warriors you control"); and a group the permanents it holds are held to by a keyword or a counter
/// ("creatures you control with menace", "creatures you control with counters on them"; CR 702, 122). "Enchanted creature and
/// other creatures that share a creature type with it" is an Aura's own group (CR 303.4, 205.3m).
/// The words are an optional "all" and "other", at most one of "attacking", a colour, "artifact", "snow" or "legendary", then
/// "creatures", "creature tokens", a subtype and "creatures", or a plural of one or two creature types, an optional "you control"
/// and an optional "with ...". A plural of a creature type with no "you control" takes "all" (its filter has no controller term);
/// a group is plural, so its verb is "get" and "gain".
/// </summary>
public sealed class AffectedGroupFamily : INodeFamily<Affected.Each>
{
    private static readonly string[] Colors = ["white", "blue", "black", "red", "green"];

    private const string AuraGroup = "enchanted creature and other creatures that share a creature type with it";

    private static readonly ObjectFilter AuraCreatures = ObjectFilter.AttachedHost
        | (ObjectFilter.Is(CardType.Creature) & ObjectFilter.SharesCreatureTypeWithAttachedHost);

    /// <summary>The creature types by their plural, as the printed text pluralises them (CR 205.3m).</summary>
    private static readonly System.Collections.Frozen.FrozenDictionary<string, CardSubtype> Plurals = Enum.GetValues<CardSubtype>()
        .Where(Majik.Core.Effects.CreatureTypes.IsCreatureType)
        .GroupBy(Plural, StringComparer.Ordinal).Where(g => g.Count() == 1)
        .ToDictionary(g => g.Key, g => g.Single(), StringComparer.Ordinal)
        .ToFrozenDictionary(StringComparer.Ordinal);

    private static string Plural(CardSubtype type)
    {
        var name = type.ToString();
        return name switch
        {
            "Elf" => "Elves", "Wolf" => "Wolves", "Werewolf" => "Werewolves", "Dwarf" => "Dwarves", "Fungus" => "Fungi",
            _ when name.EndsWith('y') && !"aeiou".Contains(name[^2]) => name[..^1] + "ies",
            _ when name.EndsWith('x') || name.EndsWith("sh", StringComparison.Ordinal) || name.EndsWith("ch", StringComparison.Ordinal) => name + "es",
            _ => name + "s",
        };
    }

    public string Id => "affected.group";

    public NodeKind Kind => NodeKind.Filter;

    public Type NodeType => typeof(Affected.Each);

    public FamilyInfo Info { get; } = new()
    {
        Rules = ["CR 611.2c", "CR 109.5", "CR 205.3m", "CR 111.1", "CR 303.4"],
        Item = SliceInfo.Item,
        Form = ProofForm.Scenarios,
        Exclusions = [new ScenarioExclusion(Scenario.Replacement, "CR 611.1, 614.1: what an effect affects is a description of objects, not an event; no replacement effect applies to it")],
    };

    public Affected.Each? Read(Phrase phrase, IGrammar grammar)
    {
        if (string.Equals(phrase.Text, AuraGroup, StringComparison.OrdinalIgnoreCase))
            return phrase.Card?.TypeLine.Contains(nameof(CardSubtype.Aura), StringComparison.Ordinal) == true
                ? new Affected.Each(Selector.Permanents(AuraCreatures))
                : null;

        var words = phrase.Text.Split(' ');
        if (words.Length == 2 && Eq(words[0], "all") && words[1] == "creatures")
            return new Affected.Each(Selector.Permanents(ObjectFilter.Is(CardType.Creature)));

        if (words.Length > 3 && Eq(words[0], "all") && words[1] == "creatures"
            && With(words[2..], phrase, grammar) is { } allRestriction)
            return new Affected.Each(Selector.Permanents(ObjectFilter.Is(CardType.Creature) & allRestriction));

        var i = 0;
        var all = false;
        if (Eq(words[i], "all") && words.Length > 1) { all = true; i++; }
        var other = false;
        if (i < words.Length && Eq(words[i], "other")) { other = true; i++; }
        ObjectFilter? mod = i < words.Length ? Modifier(i == 0 ? SliceInfo.Lower(words[i]) : words[i]) : null;
        if (mod is not null) i++;
        if (i >= words.Length) return null;

        // The noun: "creatures", "creature tokens", a type and "creatures", or a plural of one or two creature types.
        ObjectFilter? noun = null;
        var plural = false;
        var token = false;
        var head = i == 0 ? SliceInfo.Lower(words[i]) : words[i];
        if (head == "creatures") { noun = ObjectFilter.Is(CardType.Creature); i++; }
        else if (head == "permanents") { noun = ObjectFilter.Any; i++; }
        else if (head == "creature" && i + 1 < words.Length && words[i + 1] == "tokens") { noun = ObjectFilter.Is(CardType.Creature); token = true; i += 2; }
        else if (i + 1 < words.Length && words[i + 1] == "creatures" && SubtypeOf(words[i]) is { } single)
        {
            noun = ObjectFilter.Is(CardType.Creature) & ObjectFilter.Is(single);
            i += 2;
        }
        else if (Plurals.TryGetValue(words[i], out var first))
        {
            plural = true;
            noun = ObjectFilter.Is(first);
            i++;
            if (i + 1 < words.Length && words[i] == "and" && Plurals.TryGetValue(words[i + 1], out var second))
            {
                noun |= ObjectFilter.Is(second);
                i += 2;
            }
        }
        else return null;

        var mine = false;
        if (i + 1 < words.Length && words[i] == "you" && words[i + 1] == "control") { mine = true; i += 2; }
        ObjectFilter? with = null;
        if (i < words.Length) with = With(words[i..], phrase, grammar);
        if (with is null ? i != words.Length : false) return null;
        // "creatures" alone says no group ("all creatures" does), and neither does "other creatures"; a plural of a type is a group
        // of every such permanent only when it is "all" of them.
        if (plural && !mine && !all && mod is null) return null;
        if (!plural && all) return null;
        if (plural && !mine && all && mod is not null) return null;
        if (!plural && !mine && mod is null && !token && !other && with is null && noun is ObjectFilter.HasCardType) return null;

        if (Equals(noun, ObjectFilter.Any) && !mine && mod is null && !other) return null;
        var filter = noun!;
        if (mod is not null) filter &= mod;
        if (token) filter &= ObjectFilter.Token;
        if (mine) filter &= ObjectFilter.YouControl;
        if (other) filter &= ObjectFilter.Other;
        if (with is not null) filter &= with;
        return new Affected.Each(Selector.Permanents(filter));
    }

    private static CardSubtype? SubtypeOf(string word) =>
        char.IsUpper(word[0]) && Enum.TryParse<CardSubtype>(word, ignoreCase: false, out var sub) && sub.ToString() == word ? sub : null;

    private static readonly System.Text.RegularExpressions.Regex PowerWith = new(@"^with power (\d+) or (greater|less)$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>"with flying" and "with counters on them": what the group's permanents are held to.</summary>
    private static ObjectFilter? With(string[] words, Phrase phrase, IGrammar grammar)
    {
        var text = string.Join(' ', words);
        if (text == "with counters on them") return ObjectFilter.HasCounters();
        if (PowerWith.Match(text) is { Success: true } power)
            return power.Groups[2].Value == "greater"
                ? ObjectFilter.PowerAtLeast(int.Parse(power.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture))
                : ObjectFilter.PowerAtMost(int.Parse(power.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));
        if (text.StartsWith("with ", StringComparison.Ordinal))
        {
            var condition = text["with ".Length..];
            if (!condition.StartsWith("protection from ", StringComparison.Ordinal)
                && grammar.Read<Layers.AbilityDef.Keyword>(NodeKind.Keyword, phrase with { Text = condition }) is not null)
                return ObjectFilter.HasKeyword(condition);
        }
        return null;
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
        if (filter.Equals(AuraCreatures)) return AuraGroup;
        bool other = false, mine = false, token = false, creature = false;
        bool permanent = false;
        string? mod = null, with = null;
        ObjectFilter? types = null;
        foreach (var term in Terms(filter))
        {
            switch (term)
            {
                case ObjectFilter.AnyObject: permanent = true; break;
                case ObjectFilter.NotTheSource: other = true; break;
                case ObjectFilter.ControlledByYou: mine = true; break;
                case ObjectFilter.IsAToken: token = true; break;
                case ObjectFilter.IsAttackingNow: mod = "attacking"; break;
                case ObjectFilter.HasCardType { Type: CardType.Artifact }: mod = "artifact"; break;
                case ObjectFilter.HasCardSupertype s: mod = s.Supertype.ToString().ToLowerInvariant(); break;
                case ObjectFilter.HasColor c: mod = c.Color.ToString().ToLowerInvariant(); break;
                case ObjectFilter.HasCardType { Type: CardType.Creature }: creature = true; break;
                case ObjectFilter.HasCardSubtype or ObjectFilter.Or: types = term; break;
                case ObjectFilter.WithCounters { Kind: null }: with = "with counters on them"; break;
                case ObjectFilter.WithKeyword k: with = $"with {k.Keyword}"; break;
                case ObjectFilter.PowerCompared p: with = $"with power {p.Value} or {(p.AtLeast ? "greater" : "less")}"; break;
                default: throw new InvalidOperationException($"{term.GetType().Name} is not a group this family reads.");
            }
        }

        string noun;
        if (types is not null && !creature) noun = string.Join(" and ", Alternatives(types).Select(t => Plural(t)));
        else if (types is ObjectFilter.HasCardSubtype one) noun = $"{one.Subtype} creatures";
        else if (types is not null) throw new InvalidOperationException("A list of types takes no creature type term.");
        else noun = permanent ? "permanents" : token ? "creature tokens" : "creatures";

        var plural = types is not null && !creature;
        if (!other && !mine && !token && mod is null && types is null && !permanent) return with is null ? "all creatures" : $"all creatures {with}";
        return string.Join(' ', new[]
        {
            plural && !mine && mod is null ? "all" : null, other ? "other" : null, mod, noun, mine ? "you control" : null, with,
        }.Where(w => w is not null));
    }

    private static IEnumerable<CardSubtype> Alternatives(ObjectFilter types) => types switch
    {
        ObjectFilter.Or or => Alternatives(or.A).Concat(Alternatives(or.B)),
        ObjectFilter.HasCardSubtype s => [s.Subtype],
        _ => throw new InvalidOperationException($"{types.GetType().Name} is not a type list."),
    };

    private static IEnumerable<ObjectFilter> Terms(ObjectFilter filter) =>
        filter is ObjectFilter.And and ? Terms(and.A).Concat(Terms(and.B)) : [filter];
}
