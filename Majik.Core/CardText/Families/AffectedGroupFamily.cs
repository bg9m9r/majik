using System.Collections.Frozen;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Definitions;
using Majik.Core.Targeting;
using Majik.Core.ValueObjects;

namespace Majik.Core.CardText.Families;

/// <summary>
/// A group of permanents an effect acts on, picked as it resolves and no others (CR 611.2c): "creatures you control",
/// "other creatures you control", "each blocked creature", "creature tokens you control", "all creatures", the plural of a
/// creature type ("Goblins and Orcs you control"), two groups together ("red creatures and white creatures you control",
/// "each equipped creature and Equipment you control"), and a card with its namesakes ("this creature and each other creature
/// with the same name as it", CR 201.2a). "Enchanted creature and other creatures that share a creature type with it" is an
/// Aura's own group (CR 303.4, 205.3m).
/// <para>One group is an optional "each" or "all", an optional "other", at most one word before the noun (a colour, "artifact",
/// "snow", "legendary", "attacking", "blocking", "blocked", "equipped", "enchanted" or a size, "1/1"), the noun ("creature",
/// "permanent", "creature token", a type and "creature", or a creature type or two; plural without "each"), an optional "you
/// control" and an optional qualifier: "with" a keyword, keywords joined by "and/or", counters or a power; "named" the card's
/// own name; "that's a [type] or a [type]" (CR 205.3m). Two groups share one "you control". "Each" makes the subject singular,
/// "gets"; every other group is plural, "get". A plural of a creature type with no "you control" takes "all".</para>
/// <para>The words become the terms of an <see cref="ObjectFilter"/> and are written back from those terms: a term the reader
/// drops or widens is a word the line printed and the rendering has not.</para>
/// </summary>
public sealed class AffectedGroupFamily : INodeFamily<Affected.Each>
{
    private static readonly string[] Colors = ["white", "blue", "black", "red", "green"];

    private const string AuraGroup = "enchanted creature and other creatures that share a creature type with it";

    private static readonly ObjectFilter AuraCreatures = ObjectFilter.AttachedHost
        | (ObjectFilter.Is(CardType.Creature) & ObjectFilter.SharesCreatureTypeWithAttachedHost);

    private const string AndNamesakes = " and each other creature with the same name as it";

    private static readonly ObjectFilter Creature = ObjectFilter.Is(CardType.Creature);

    /// <summary>The source itself, and every other creature that has a name in common with it.</summary>
    private static readonly ObjectFilter SourceAndNamesakes =
        !ObjectFilter.Other | (Creature & ObjectFilter.Other & ObjectFilter.SharesNameWithSource);

    private static readonly ObjectFilter Equipped = ObjectFilter.HasAttached(ObjectFilter.Is(CardSubtype.Equipment));

    private static readonly ObjectFilter Enchanted = ObjectFilter.Enchanted;

    private static readonly System.Text.RegularExpressions.Regex Size = new(@"^(\d+)/(\d+)$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static readonly System.Text.RegularExpressions.Regex ThatIs = new(@"^that's (an?) (\w+) or (an?) (\w+)$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static readonly System.Text.RegularExpressions.Regex PowerWith = new(@"^with power (\d+) or (greater|less)$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>Permanent subtypes by their plural (CR 205.3).</summary>
    private static readonly System.Collections.Frozen.FrozenDictionary<string, CardSubtype> Plurals = Enum.GetValues<CardSubtype>()
        .Where(IsPermanentSubtype)
        .GroupBy(Plural, StringComparer.Ordinal).Where(g => g.Count() == 1)
        .ToDictionary(g => g.Key, g => g.Single(), StringComparer.Ordinal)
        .ToFrozenDictionary(StringComparer.Ordinal);

    private static string Plural(CardSubtype type)
    {
        var name = type.ToString();
        return name switch
        {
            "Equipment" => "Equipment",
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
        Rules = ["CR 611.2c", "CR 109.5", "CR 201.2a", "CR 205.3m", "CR 111.1", "CR 301.5", "CR 303.4", "CR 509.1h"],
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

        if (phrase.Text.EndsWith(AndNamesakes, StringComparison.Ordinal))
        {
            var self = phrase.Text[..^AndNamesakes.Length];
            return SelfReference.IsWholeReference(self, phrase.Card)
                ? new Affected.Each(Selector.Permanents(SourceAndNamesakes), sourceReference: self)
                : null;
        }

        var words = phrase.Text.Split(' ');
        words[0] = IsTypeWord(words[0]) ? words[0] : SliceInfo.Lower(words[0]);
        var each = words[0] == "each";
        if (each) words = words[1..];
        if (words.Length == 0) return null;
        var filter = Group(words, each, phrase, grammar) ?? Joined(words, each);
        return filter is null ? null : new Affected.Each(Selector.Permanents(filter), distributive: each);
    }

    /// <summary>One group, with its "other", controller and qualifier.</summary>
    private static ObjectFilter? Group(string[] words, bool each, Phrase phrase, IGrammar grammar)
    {
        var i = 0;
        var all = !each && words[i] == "all" && words.Length > 1;
        if (all) i++;
        var other = i < words.Length && words[i] == "other";
        if (other) i++;
        if (Member(words, ref i, each) is not { } member) return null;

        var mine = false;
        if (i + 1 < words.Length && words[i] == "you" && words[i + 1] == "control") { mine = true; i += 2; }
        ObjectFilter? qualifier = null;
        if (i < words.Length)
        {
            qualifier = Qualifier(string.Join(' ', words[i..]), member, each, phrase, grammar);
            if (qualifier is null) return null;
        }

        // Without "each": "creatures" alone says no group ("all creatures" does), and neither does "permanents" alone; a plural of
        // a type is a group of every such permanent only when it is "all" of them.
        var bare = !mine && !other && member.Modifier is null && !member.Token;
        if (!each)
        {
            if (member.TypesByName && !mine && (member.Modifier is null ? !all : all)) return null;
            if (!member.TypesByName && all && !(bare && member.Noun.Equals(Creature))) return null;
            if (bare && !all && qualifier is null && member.Noun is ObjectFilter.HasCardType) return null;
            if (member.Noun.Equals(ObjectFilter.Any) && !mine && member.Modifier is null && !other) return null;
        }

        var filter = member.Filter;
        if (mine) filter &= ObjectFilter.YouControl;
        if (other) filter &= ObjectFilter.Other;
        if (qualifier is not null) filter &= qualifier;
        return filter;
    }

    /// <summary>Two groups that share one "you control": the union, so a permanent that is in both is in it once.</summary>
    private static ObjectFilter? Joined(string[] words, bool each)
    {
        if (words.Length < 5 || words[^2] != "you" || words[^1] != "control") return null;
        var i = 0;
        if (Member(words, ref i, each) is not { } first) return null;
        // Two bare subtypes form a single noun, including when a status qualifies it.
        if (i == words.Length - 2 && first.Noun is ObjectFilter.Or) return first.Filter & ObjectFilter.YouControl;
        if (i >= words.Length || words[i] != "and") return null;
        i++;
        if (Member(words, ref i, each) is not { } second || i != words.Length - 2) return null;
        // A supertype qualifies coordinated card types ("legendary creatures and planeswalkers").
        // Separately modified branches retain their own modifiers ("red creatures and white creatures").
        var both = first.Modifier is ObjectFilter.HasCardSupertype && second.Modifier is null
            && first.Noun is ObjectFilter.HasCardType && second.Noun is ObjectFilter.HasCardType
            ? ((first with { Modifier = null }).Filter | second.Filter) & first.Modifier
            : first.Filter | second.Filter;
        return both & ObjectFilter.YouControl;
    }

    /// <summary>The word before a noun and the noun. <see cref="TypesByName"/>: the noun is creature types, with no "creature".</summary>
    private sealed record Words(ObjectFilter Noun, ObjectFilter? Modifier, bool Token, bool TypesByName)
    {
        public ObjectFilter Filter
        {
            get
            {
                var filter = Noun;
                if (Modifier is not null) filter &= Modifier;
                return Token ? filter & ObjectFilter.Token : filter;
            }
        }
    }

    private static Words? Member(string[] words, ref int i, bool each)
    {
        if (i >= words.Length) return null;
        var modifier = words[i] == "artifact" && (i + 1 == words.Length || words[i + 1] is "and" or "you" or "with" or "named")
            ? null : Modifier(words[i]);
        if (modifier is not null) i++;
        if (i >= words.Length) return null;

        var creature = each ? "creature" : "creatures";
        var word = words[i];
        var next = i + 1 < words.Length ? words[i + 1] : null;
        if (!each && word == "creature" && next == "tokens" || each && word == "creature" && next == "token")
        {
            i += 2;
            return new Words(Creature, modifier, Token: true, TypesByName: false);
        }

        if (word == creature) { i++; return new Words(Creature, modifier, false, false); }
        if (word == (each ? "permanent" : "permanents")) { i++; return new Words(ObjectFilter.Any, modifier, false, false); }
        if (next == creature && SubtypeOf(word) is { } single)
        {
            i += 2;
            return new Words(Creature & ObjectFilter.Is(single), modifier, false, false);
        }

        if (CardTypeNamed(word, each) is { } cardType)
        {
            i++;
            return new Words(ObjectFilter.Is(cardType), modifier, false, false);
        }

        if (TypeNamed(word, each) is not { } first) return null;
        i++;
        var types = ObjectFilter.Is(first);
        // "Goblins and Orcs": two types in the plural are one noun. "Each ... and ..." is two groups.
        if (!each && i + 1 < words.Length && words[i] == "and" && TypeNamed(words[i + 1], each) is { } second)
        {
            types |= ObjectFilter.Is(second);
            i += 2;
        }

        return new Words(types, modifier, false, TypesByName: true);
    }

    private static CardType? CardTypeNamed(string word, bool each)
    {
        var singular = !each && word.EndsWith('s') ? word[..^1] : word;
        return word == (each ? singular : singular + "s") && CardTypeWords.TryParse(singular, out var type)
            && type is CardType.Artifact or CardType.Battle or CardType.Enchantment or CardType.Land or CardType.Planeswalker
            && type.ToString().Equals(singular, StringComparison.OrdinalIgnoreCase)
                ? type : null;
    }

    private static bool IsPermanentSubtype(CardSubtype type) =>
        type is not (CardSubtype.Adventure or CardSubtype.Arcane or CardSubtype.Lesson or CardSubtype.Omen or CardSubtype.Trap);

    // Subtype nouns keep the capital and name the subtype independently of card type (CR 205.3).
    private static CardSubtype? TypeNamed(string word, bool each)
    {
        if (!each) return Plurals.TryGetValue(word, out var plural) ? plural : null;
        return SubtypeOf(word) is { } type && IsPermanentSubtype(type)
            ? type : null;
    }

    // A type keeps its capital at the start of a sentence; every other word is read in lower case.
    private static bool IsTypeWord(string word) => Plurals.ContainsKey(word) || SubtypeOf(word) is not null;

    private static CardSubtype? SubtypeOf(string word) =>
        word.Length > 0 && char.IsUpper(word[0]) && Enum.TryParse<CardSubtype>(word, ignoreCase: false, out var sub) && sub.ToString() == word ? sub : null;

    private static ObjectFilter? Modifier(string word)
    {
        if (word == "attacking") return ObjectFilter.Attacking;
        if (word == "blocking") return new ObjectFilter.Blocking();
        if (word == "blocked") return ObjectFilter.Blocked;
        if (word == "equipped") return Equipped;
        if (word == "enchanted") return Enchanted;
        if (word == "artifact") return ObjectFilter.Is(CardType.Artifact);
        if (word == "snow") return ObjectFilter.Is(CardSupertype.Snow);
        if (word == "legendary") return ObjectFilter.Is(CardSupertype.Legendary);
        if (Size.Match(word) is { Success: true } size
            && Number(size.Groups[1].Value) is { } power && Number(size.Groups[2].Value) is { } toughness)
            return new ObjectFilter.ExactPt(power, toughness);
        return Colors.Contains(word) ? ObjectFilter.Is(Enum.Parse<ManaColor>(word, ignoreCase: true)) : null;
    }

    private static int? Number(string digits) =>
        (digits.Length == 1 || digits[0] != '0') &&
        int.TryParse(digits, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value)
            ? value : null;

    /// <summary>What follows the noun and the controller: what the group's permanents are held to.</summary>
    private static ObjectFilter? Qualifier(string text, Words member, bool each, Phrase phrase, IGrammar grammar)
    {
        if (text.StartsWith("named ", StringComparison.Ordinal))
        {
            // Only the card's own name: the words of another card's name say nothing of where it ends.
            var name = text["named ".Length..];
            return OwnNames(phrase.Card).Contains(name, StringComparer.Ordinal) ? ObjectFilter.Named(name) : null;
        }

        if (each && member.Noun.Equals(Creature) && ThatIs.Match(text) is { Success: true } either
            && SubtypeOf(either.Groups[2].Value) is { } one && SubtypeOf(either.Groups[4].Value) is { } two
            && either.Groups[1].Value == LineText.Article(either.Groups[2].Value)
            && either.Groups[3].Value == LineText.Article(either.Groups[4].Value))
            return ObjectFilter.Is(one) | ObjectFilter.Is(two);

        if (text == CounterWords(null, each)) return ObjectFilter.HasCounters();
        if (text == CounterWords(CounterType.PlusOnePlusOne, each)) return ObjectFilter.HasCounters(CounterType.PlusOnePlusOne);
        if (PowerWith.Match(text) is { Success: true } power && Number(power.Groups[1].Value) is { } value)
            return power.Groups[2].Value == "greater"
                ? ObjectFilter.PowerAtLeast(value)
                : ObjectFilter.PowerAtMost(value);
        if (!text.StartsWith("with ", StringComparison.Ordinal)) return null;
        var list = text["with ".Length..];
        var keywords = list.Split([", and/or ", " and/or ", ", "], StringSplitOptions.None);
        if (KeywordList(keywords) != list) return null;
        ObjectFilter? any = null;
        foreach (var keyword in keywords)
        {
            if (keyword.StartsWith("protection from ", StringComparison.Ordinal)
                || grammar.Read<Layers.AbilityDef.Keyword>(NodeKind.Keyword, phrase with { Text = keyword }) is null) return null;
            any = any is null ? ObjectFilter.HasKeyword(keyword) : any | ObjectFilter.HasKeyword(keyword);
        }

        return any;
    }

    private static string CounterWords(CounterType? kind, bool each)
    {
        var plus = kind is null ? "" : "+1/+1 ";
        return each ? $"with a {plus}counter on it" : $"with {plus}counters on them";
    }

    private static string KeywordList(IReadOnlyList<string> keywords) => keywords.Count switch
    {
        1 => keywords[0],
        2 => $"{keywords[0]} and/or {keywords[1]}",
        _ => $"{string.Join(", ", keywords.Take(keywords.Count - 1))}, and/or {keywords[^1]}",
    };

    private static IEnumerable<string> OwnNames(Majik.Core.CardData.CardEntity? card) =>
        card is null ? [] : card.Name.Split(" // ").Concat(card.Faces.Select(f => f.Name));

    public string Render(Affected.Each node, IRenderer renderer)
    {
        if (node.Filter is not ZoneSelector { Zone: Zones.ZoneType.Battlefield } selector)
            throw new InvalidOperationException("A group subject selects permanents on the battlefield.");
        var filter = selector.Filter;
        if (filter.Equals(AuraCreatures)) return AuraGroup;
        if (filter.Equals(SourceAndNamesakes)) return (node.SourceReference ?? SelfReference.Mark) + AndNamesakes;
        var terms = Terms(filter).ToList();
        var each = node.Distributive;

        if (terms.OfType<ObjectFilter.Or>().FirstOrDefault(IsUnion) is { } union)
        {
            if (!terms.Remove(ObjectFilter.YouControl) || !terms.Remove(union))
                throw new InvalidOperationException("Joined groups require a shared controller.");
            var left = Phrased(Terms(union.A).Concat(terms), each);
            var words = $"{left} and {Phrased(Terms(union.B), each)} you control";
            if (!filter.Equals(Joined(words.Split(' '), each)))
                throw new InvalidOperationException("The printed modifier would have a different scope.");
            return (each ? "each " : "") + words;
        }

        return (each ? "each " : "") + Phrased(terms, each, whole: true);
    }

    /// <summary>An "or" of two groups, not of two types or of two keywords.</summary>
    private static bool IsUnion(ObjectFilter.Or or) =>
        !Alternatives(or).All(a => a is ObjectFilter.HasCardSubtype) && !Alternatives(or).All(a => a is ObjectFilter.WithKeyword);

    /// <summary>The words of one group's terms. Each term has one place in the phrase: a second one for a place, or a term with
    /// none, is a filter these words do not say.</summary>
    private static string Phrased(IEnumerable<ObjectFilter> terms, bool each, bool whole = false)
    {
        bool other = false, mine = false, token = false, creature = false, permanent = false, artifact = false;
        CardType? cardType = null;
        string? mod = null, qualifier = null;
        List<CardSubtype>? types = null;
        void Fill(ref string? place, string words) =>
            place = place is null ? words : throw new InvalidOperationException($"\"{place}\" and \"{words}\" have one place in a group.");
        foreach (var term in terms)
        {
            switch (term)
            {
                case ObjectFilter.AnyObject when !permanent: permanent = true; break;
                case ObjectFilter.NotTheSource when whole && !other: other = true; break;
                case ObjectFilter.ControlledByYou when whole && !mine: mine = true; break;
                case ObjectFilter.IsAToken when !token: token = true; break;
                case ObjectFilter.IsAttackingNow: Fill(ref mod, "attacking"); break;
                case ObjectFilter.Blocking: Fill(ref mod, "blocking"); break;
                case ObjectFilter.IsBlockedNow: Fill(ref mod, "blocked"); break;
                case ObjectFilter.WithAttached a when a.Equals(Equipped): Fill(ref mod, "equipped"); break;
                case ObjectFilter.WithAttached a when a.Equals(Enchanted): Fill(ref mod, "enchanted"); break;
                case ObjectFilter.ExactPt pt: Fill(ref mod, $"{pt.Power}/{pt.Toughness}"); break;
                case ObjectFilter.HasCardType { Type: CardType.Artifact } when !artifact: artifact = true; break;
                case ObjectFilter.HasCardSupertype s: Fill(ref mod, s.Supertype.ToString().ToLowerInvariant()); break;
                case ObjectFilter.HasColor c: Fill(ref mod, c.Color.ToString().ToLowerInvariant()); break;
                case ObjectFilter.HasCardType { Type: CardType.Creature } when !creature: creature = true; break;
                case ObjectFilter.HasCardType t when cardType is null && t.Type is CardType.Battle or CardType.Enchantment
                    or CardType.Land or CardType.Planeswalker: cardType = t.Type; break;
                case ObjectFilter.HasCardSubtype or ObjectFilter.Or when types is null && Alternatives(term).All(a => a is ObjectFilter.HasCardSubtype):
                    types = [.. Alternatives(term).Select(a => ((ObjectFilter.HasCardSubtype)a).Subtype)];
                    break;
                case ObjectFilter.WithCounters c when whole && (c.Kind is null || c.Kind == CounterType.PlusOnePlusOne): Fill(ref qualifier, CounterWords(c.Kind, each)); break;
                case ObjectFilter.PowerCompared p when whole: Fill(ref qualifier, $"with power {p.Value} or {(p.AtLeast ? "greater" : "less")}"); break;
                case ObjectFilter.HasName n when whole: Fill(ref qualifier, $"named {n.Name}"); break;
                case ObjectFilter.WithKeyword or ObjectFilter.Or when whole && Alternatives(term).All(a => a is ObjectFilter.WithKeyword):
                    Fill(ref qualifier, "with " + KeywordList([.. Alternatives(term).Select(a => ((ObjectFilter.WithKeyword)a).Keyword)]));
                    break;
                default: throw new InvalidOperationException($"{term.GetType().Name} is not a group this family reads.");
            }
        }

        if (artifact)
        {
            if (creature || permanent || types is not null) Fill(ref mod, "artifact");
            else if (cardType is null) cardType = CardType.Artifact;
            else throw new InvalidOperationException("The group has two card type nouns.");
        }
        if (permanent && (creature || types is not null) || token && (!creature || types is not null)
            || cardType is not null && (creature || permanent || types is not null))
            throw new InvalidOperationException("The group noun cannot express all of these filter terms.");

        string noun;
        var byName = types is not null && !creature;
        if (byName)
            noun = string.Join(" and ", types!.Select(t => each ? t.ToString() : Plural(t)));
        else if (types is { Count: 1 }) noun = $"{types[0]} {(each ? "creature" : "creatures")}";
        else if (types is { Count: 2 } && each && qualifier is null)
        {
            noun = "creature";
            qualifier = $"that's {LineText.Article(types[0].ToString())} {types[0]} or {LineText.Article(types[1].ToString())} {types[1]}";
        }
        else if (types is not null) throw new InvalidOperationException("These creature types are not a group this family reads.");
        else if (cardType is { } type) noun = type.ToString().ToLowerInvariant() + (each ? "" : "s");
        else if (permanent) noun = each ? "permanent" : "permanents";
        else if (creature) noun = token ? (each ? "creature token" : "creature tokens") : each ? "creature" : "creatures";
        else throw new InvalidOperationException("A group has a noun.");

        // "All" says a group that nothing else says is one: all creatures, or all of a creature type.
        var all = whole && !each && !mine && mod is null
            && (byName || !other && !token && !permanent && types is null && (qualifier is null || qualifier.StartsWith("with ", StringComparison.Ordinal)));
        return string.Join(' ', new[] { all ? "all" : null, other ? "other" : null, mod, noun, mine ? "you control" : null, qualifier }
            .Where(w => w is not null));
    }

    private static IEnumerable<ObjectFilter> Alternatives(ObjectFilter filter) =>
        filter is ObjectFilter.Or or ? Alternatives(or.A).Concat(Alternatives(or.B)) : [filter];

    private static IEnumerable<ObjectFilter> Terms(ObjectFilter filter) =>
        filter is ObjectFilter.And and ? Terms(and.A).Concat(Terms(and.B)) : [filter];
}
