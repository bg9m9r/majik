using System.Text.RegularExpressions;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Targeting;
using Majik.Core.ValueObjects;

namespace Majik.Core.CardText.Families;

/// <summary>
/// "target creature", "another target creature you control", "target attacking Zombie": one requirement of an ability's
/// targets (CR 115.1, 601.2c, 602.2b). The permanent selector holds the type, colour,
/// status and controller terms. The source-exclusion rule and cardinality belong to the
/// target slot. Rendering reads those fields independently of the prompt's display label.
/// </summary>
public sealed class TargetPhraseFamily : INodeFamily<TargetSpec>
{
    public string Id => "filter.target";

    public NodeKind Kind => NodeKind.Filter;

    public Type NodeType => typeof(TargetSpec);

    public FamilyInfo Info { get; } = new()
    {
        Rules = ["CR 115.1", "CR 601.2c", "CR 602.2b", "CR 608.2b"],
        Item = SliceInfo.Item,
        Form = ProofForm.Scenarios,
        Exclusions = [new ScenarioExclusion(Scenario.Replacement, "CR 115.1, 614.1: choosing a target is the controller's choice as the ability is put on the stack, not an event a replacement effect modifies")],
    };

    public TargetSpec? Read(Phrase phrase, IGrammar grammar)
    {
        var text = SliceInfo.Lower(phrase.Text);
        var target = text.IndexOf("target ", StringComparison.Ordinal);
        if (target < 0) return null;
        var prefix = text[..target];
        var body = text[(target + "target ".Length)..];
        var count = ReadCount(prefix);
        if (count is not { } terms) return null;
        var singular = terms.Max > 1 ? ReadPlural(body) : body;
        var filter = singular is null ? null : ReadFilter(singular);
        if (filter is null) return null;
        var rendered = WriteFilter(filter);
        if ((terms.Max > 1 ? WritePlural(rendered) : rendered) != body) return null;
        return new TargetSpec(Selector.Permanents(filter), terms.Min, terms.Max, new TargetRules(terms.Other))
        {
            Description = text,
        };
    }

    private static (int Min, int Max, bool Other)? ReadCount(string prefix)
    {
        if (prefix == "") return (1, 1, false);
        if (prefix == "another ") return (1, 1, true);
        var other = prefix.EndsWith(" other ", StringComparison.Ordinal);
        var count = other ? prefix[..^" other ".Length] : prefix.TrimEnd();
        if (count == "any number of") return (0, int.MaxValue, other);
        var optional = count.StartsWith("up to ", StringComparison.Ordinal);
        var n = LineText.NumberOf(optional ? count["up to ".Length..] : count);
        return n > (optional ? 0 : 1) ? (optional ? 0 : n, n, other) : null;
    }

    private static string CountText(TargetSpec spec)
    {
        if (spec is { Min: 1, Max: 1 }) return spec.Rules.NotItsSource ? "another " : "";
        var count = spec switch
        {
            { Min: 0, Max: int.MaxValue } => "any number of",
            { Min: 0 } when LineText.NumberWord(spec.Max) is { } n => $"up to {n}",
            _ when spec.Min == spec.Max && LineText.NumberWord(spec.Max) is { } n => n,
            _ => throw new InvalidOperationException("The count has no printed wording."),
        };
        return spec.Rules.NotItsSource ? $"{count} other " : $"{count} ";
    }

    // The counted readings are creature nouns; other plural noun forms have their own readings.
    private static readonly Regex CreatureNoun = new(@"\bcreature\b", RegexOptions.CultureInvariant);
    private static readonly Regex CreaturePlural = new(@"\bcreatures\b", RegexOptions.CultureInvariant);

    private static string? ReadPlural(string body) =>
        CreaturePlural.IsMatch(body) ? CreaturePlural.Replace(body, "creature", 1) : null;

    private static string WritePlural(string body) => CreatureNoun.Replace(body, "creatures", 1);

    public string Render(TargetSpec node, IRenderer renderer)
    {
        if (node.Filter is not ZoneSelector { Zone: Zones.ZoneType.Battlefield } selector
            || node.Rules.DistinctFromRequest is not null || node.Rules.ControlledByRequest is not null)
            throw new InvalidOperationException("Expected a single independent battlefield target.");
        var body = WriteFilter(selector.Filter);
        // A tree with status moved inside an alternative must not print the
        // same words as a tree with status shared across the whole list.
        if (ReadFilter(body) != selector.Filter)
            throw new InvalidOperationException("The target filter has no unambiguous printed wording.");
        return $"{CountText(node)}target {(node.Max > 1 ? WritePlural(body) : body)}";
    }

    // In the noun, "or" joins
    // alternatives in the same slot ("red or green creature", "attacking or blocking creature").
    private static readonly (string Text, ObjectFilter Filter)[] Suffixes =
    [
        (" with a +1/+1 counter on it", ObjectFilter.HasCounters(CounterType.PlusOnePlusOne)),
        (" with a counter on it", ObjectFilter.HasCounters()),
        (" without flying", !ObjectFilter.HasKeyword("flying")),
        (" with flying", ObjectFilter.HasKeyword("flying")),
        (" with toxic", ObjectFilter.HasKeyword("toxic")),
        (" that's attacking alone", new ObjectFilter.IsAttackingAlone()),
        (" blocking this creature", new ObjectFilter.BlocksSource()),
        (" you control", ObjectFilter.YouControl),
    ];

    private static readonly ObjectFilter Colorless = !(ObjectFilter.Is(ManaColor.White) | ObjectFilter.Is(ManaColor.Blue)
        | ObjectFilter.Is(ManaColor.Black) | ObjectFilter.Is(ManaColor.Red) | ObjectFilter.Is(ManaColor.Green));

    private static ObjectFilter? ReadFilter(string text)
    {
        foreach (var (suffix, filter) in Suffixes)
            if (text.EndsWith(suffix, StringComparison.Ordinal))
                return WithRider(text[..^suffix.Length], filter);
        var power = Regex.Match(text, @"^(.+) with power (\d+) or (greater|less)$");
        if (power.Success && int.TryParse(power.Groups[2].Value, out var n))
            return WithRider(power.Groups[1].Value, new ObjectFilter.PowerCompared(n, power.Groups[3].Value == "greater"));

        if (text.StartsWith("nonattacking, nonblocking ", StringComparison.Ordinal))
            return !text.Contains(" or ", StringComparison.Ordinal) && ReadFilter(text["nonattacking, nonblocking ".Length..]) is { } idle
                ? ((!ObjectFilter.Attacking) & !new ObjectFilter.Blocking()) & idle : null;

        var words = text.Split(' ');
        var join = Array.IndexOf(words, "or");
        if (join >= 0 && ReadIndependentBranches(words, join) is { } independent) return independent;
        if (join >= 0
            && words.Take(join).Any(word => IsStatus(Term(word.TrimEnd(',')))))
            return IsStatus(Term(words[0].TrimEnd(','))) ? ReadStatusUnion(text) : null;
        if (!words.Any(word => IsNoun(Term(word)))) return null;
        if (words.Any(word => Term(word) is ObjectFilter.Not { A: ObjectFilter.HasCardSubtype })
            && !words.Any(word => Term(word) is ObjectFilter.HasCardType or ObjectFilter.AnyObject)) return null;
        return ReadTerms(words);
    }

    // A controller after two complete noun phrases qualifies both. A trailing
    // characteristic can qualify just the final noun ("artifact or creature with flying").
    // Leave that wording unread until its scope has a proof.
    private static ObjectFilter? WithRider(string text, ObjectFilter rider)
    {
        var noun = ReadFilter(text);
        if (noun is null || rider != ObjectFilter.YouControl && HasAlternativeNouns(noun)) return null;
        return noun & rider;
    }

    private static bool HasAlternativeNouns(ObjectFilter term) => term switch
    {
        ObjectFilter.And(var left, var right) => HasAlternativeNouns(left) || HasAlternativeNouns(right),
        ObjectFilter.Or(var first, _) => IsNoun(first) || first is ObjectFilter.And || HasAlternativeNouns(first),
        _ => false,
    };

    // Independent alternatives have a complete noun on each side and an explicit
    // modifier on the right: "artifact or non-Aura enchantment", "Saga or enchantment
    // creature". Two creature subtypes instead share their trailing noun.
    private static ObjectFilter? ReadIndependentBranches(string[] words, int join)
    {
        if (join == 0 || words.Length != join + 3 || !IsNoun(Term(words[join - 1]))
            || Term(words[^1]) is not ObjectFilter.HasCardType || Term(words[^2]) is not { } modifier) return null;
        if (modifier is not (ObjectFilter.HasCardType or ObjectFilter.HasColor or ObjectFilter.HasCardSupertype
            or ObjectFilter.Not { A: ObjectFilter.HasCardSubtype }) && !IsStatus(modifier)) return null;
        if (IsStatus(modifier) && (join < 2 || words[join - 1] != words[^1])) return null;
        return ReadTerms(words[..join]) is { } left && ReadTerms(words[(join + 1)..]) is { } right ? left | right : null;
    }

    // A leading status shares scope over a list of creature subtypes. A list
    // of statuses shares the trailing noun. Independently modified creature
    // branches each repeat "creature". Other mixed nouns leave scope unclear.
    private static ObjectFilter? ReadStatusUnion(string text)
    {
        var parts = Regex.Split(text, ", or |, | or ");
        var first = parts[0].Split(' ');
        var last = parts[^1].Split(' ');
        if (last.Length > 1 && parts.SkipLast(1).All(part => IsStatus(Term(part))) && IsStatus(Term(last[0]))
            && ReadFilter(string.Join(' ', last.Skip(1))) is { } noun)
            return parts.SkipLast(1).Select(part => Term(part)!).Append(Term(last[0])!).Aggregate(Union) & noun;

        if (first.Length != 2 || Term(first[0]) is not { } status || !IsCreatureSubtype(Term(first[1]))) return null;
        var names = parts.Skip(1).ToArray();
        var hasCreature = last is [_, "creature"];
        if (hasCreature) names[^1] = last[0];
        if (!names.All(name => IsCreatureSubtype(Term(name)))) return null;
        var shared = status & names.Prepend(first[1]).Select(name => Term(name)!).Aggregate(Union);
        return hasCreature ? shared & ObjectFilter.Is(CardType.Creature) : shared;
    }

    private static ObjectFilter Union(ObjectFilter left, ObjectFilter right) => left | right;

    private static bool IsCreatureSubtype(ObjectFilter? term) =>
        term is ObjectFilter.HasCardSubtype subtype && CreatureTypes.IsCreatureType(subtype.Subtype);

    private static bool IsStatus(ObjectFilter? term) => term is ObjectFilter.IsAttackingNow or ObjectFilter.Blocking
        or ObjectFilter.IsTappedNow or ObjectFilter.Not { A: ObjectFilter.IsTappedNow or ObjectFilter.IsAttackingNow or ObjectFilter.Blocking }
        || Equals(term, ObjectFilter.Enchanted);

    private static bool IsNoun(ObjectFilter? term) => term is ObjectFilter.HasCardType or ObjectFilter.HasCardSubtype
        or ObjectFilter.IsAToken or ObjectFilter.AnyObject or ObjectFilter.IsCommander;

    private static bool SharesSlot(ObjectFilter first, ObjectFilter next) => IsNoun(first) && IsNoun(next)
        || IsStatus(first) && IsStatus(next)
        || (first is ObjectFilter.HasColor || first.Equals(Colorless)) && (next is ObjectFilter.HasColor || next.Equals(Colorless));

    private static bool CanModifyNounList(ObjectFilter.Or nouns, ObjectFilter? prefix, bool last)
    {
        if (IsCreatureSubtype(nouns.A) && IsCreatureSubtype(nouns.B)) return true;
        return last && nouns is { A: ObjectFilter.HasCardType, B: ObjectFilter.HasCardType }
            && prefix is ObjectFilter.Or { A: ObjectFilter.HasColor, B: ObjectFilter.HasColor };
    }

    private static ObjectFilter? ReadTerms(string[] words)
    {
        ObjectFilter? result = null;
        for (var i = 0; i < words.Length; i++)
        {
            if (Term(words[i]) is not { } group) return null;
            var first = group;
            while (i + 2 < words.Length && words[i + 1] == "or")
            {
                if (Term(words[i + 2]) is not { } alternative || !SharesSlot(first, alternative)) return null;
                group |= alternative;
                i += 2;
            }
            // A modifier on just one side of dissimilar nouns leaves scope open
            // ("legendary creature or Vehicle"). Creature subtypes share modifiers.
            // Two parallel lists ("black or green creature or planeswalker") share both slots.
            if (group is ObjectFilter.Or nouns && IsNoun(first) && (result is not null || i + 1 < words.Length)
                && !CanModifyNounList(nouns, result, i + 1 == words.Length))
                return null;
            result = result is null ? group : result & group;
        }
        return result;
    }

    private static ObjectFilter? Term(string word)
    {
        if (word == "attacking") return ObjectFilter.Attacking;
        if (word == "blocking") return new ObjectFilter.Blocking();
        if (word == "nonattacking") return !ObjectFilter.Attacking;
        if (word == "nonblocking") return !new ObjectFilter.Blocking();
        if (word == "tapped") return ObjectFilter.Tapped;
        if (word == "untapped") return !ObjectFilter.Tapped;
        if (word == "enchanted") return ObjectFilter.Enchanted;
        if (word == "commander") return new ObjectFilter.IsCommander();
        if (word == "token") return ObjectFilter.Token;
        if (word == "permanent") return ObjectFilter.Any;
        if (word == "colorless") return Colorless;
        if (word is "white" or "blue" or "black" or "red" or "green")
            return ObjectFilter.Is(Enum.Parse<ManaColor>(word, true));
        if (word is "legendary" or "snow") return ObjectFilter.Is(Enum.Parse<CardSupertype>(word, true));
        if (word is "artifact" or "creature" or "planeswalker" or "land" or "enchantment")
            return ObjectFilter.Is(Enum.Parse<CardType>(word, true));
        var pt = word.Split('/');
        if (pt.Length == 2 && int.TryParse(pt[0], out var p) && int.TryParse(pt[1], out var t))
            return new ObjectFilter.ExactPt(p, t);
        bool negative = word.StartsWith("non-", StringComparison.Ordinal);
        var name = negative ? word[4..] : word;
        if (name.Length == 0 || !char.IsUpper(name[0])
            || !Enum.TryParse<CardSubtype>(name.Replace("-", ""), out var subtype)
            || name != SubtypeWord(subtype)) return null;
        return negative ? !ObjectFilter.Is(subtype) : ObjectFilter.Is(subtype);
    }

    private static string SubtypeWord(CardSubtype subtype) => subtype == CardSubtype.AssemblyWorker ? "Assembly-Worker" : subtype.ToString();

    private static string WriteFilter(ObjectFilter filter)
    {
        if (filter.Equals(Colorless)) return "colorless";
        if (filter is ObjectFilter.And and)
        {
            if (and.A is ObjectFilter.And(ObjectFilter.Not { A: ObjectFilter.IsAttackingNow }, ObjectFilter.Not { A: ObjectFilter.Blocking }))
                return $"nonattacking, nonblocking {WriteFilter(and.B)}";
            foreach (var (suffix, term) in Suffixes)
                if (and.B.Equals(term)) return WriteFilter(and.A) + suffix;
            if (and.B is ObjectFilter.PowerCompared power)
                return $"{WriteFilter(and.A)} with power {power.Value} or {(power.AtLeast ? "greater" : "less")}";
            return $"{WriteFilter(and.A)} {WriteFilter(and.B)}";
        }
        return filter switch
        {
            ObjectFilter.Or or => WriteUnion(or),
            ObjectFilter.HasCardType type => type.Type.ToString().ToLowerInvariant(),
            ObjectFilter.HasCardSupertype type => type.Supertype.ToString().ToLowerInvariant(),
            ObjectFilter.HasCardSubtype type => SubtypeWord(type.Subtype),
            ObjectFilter.Not { A: ObjectFilter.HasCardSubtype sub } => "non-" + WriteFilter(sub),
            ObjectFilter.HasColor color => color.Color.ToString().ToLowerInvariant(),
            ObjectFilter.ExactPt pt => $"{pt.Power}/{pt.Toughness}",
            ObjectFilter.IsAttackingNow => "attacking",
            ObjectFilter.Blocking => "blocking",
            ObjectFilter.Not { A: ObjectFilter.IsAttackingNow } => "nonattacking",
            ObjectFilter.Not { A: ObjectFilter.Blocking } => "nonblocking",
            ObjectFilter.IsTappedNow => "tapped",
            ObjectFilter.Not { A: ObjectFilter.IsTappedNow } => "untapped",
            ObjectFilter.WithAttached a when a.Equals(ObjectFilter.Enchanted) => "enchanted",
            ObjectFilter.IsCommander => "commander",
            ObjectFilter.IsAToken => "token",
            ObjectFilter.AnyObject => "permanent",
            _ => throw new InvalidOperationException($"No target wording for {filter}."),
        };
    }

    private static string WriteUnion(ObjectFilter.Or union)
    {
        var terms = new List<string> { WriteFilter(union.B) };
        var left = union.A;
        while (left is ObjectFilter.Or preceding)
        {
            terms.Add(WriteFilter(preceding.B));
            left = preceding.A;
        }
        terms.Add(WriteFilter(left));
        terms.Reverse();
        return terms.Count == 2 ? string.Join(" or ", terms) : string.Join(", ", terms.Take(terms.Count - 1)) + ", or " + terms[^1];
    }
}
