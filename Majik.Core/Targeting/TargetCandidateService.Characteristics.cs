using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.ValueObjects;

namespace Majik.Core.Targeting;

public static partial class TargetCandidateService
{
    private static readonly Regex NounPhraseEnd = new(
        @"\s+(?:with|without|where|whose|that(?!'s\b|\s+(?:is|are)\b)|equal\s+to|less\s+than|greater\s+than|for\s+each|from|in|to|if|and\s+(?:it|that|its|each|you|then))\b",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// The part of a target description that describes the target itself:
    /// "target creature with mana value less than or equal to the number of
    /// lands you control" is "target creature". A controller or colour word
    /// after it ("the number of lands you control") qualifies something else
    /// (CR 115.1: only the words naming the target restrict it).
    /// </summary>
    internal static string TargetNounPhrase(string? description)
    {
        var d = (description ?? string.Empty).ToLowerInvariant().Trim();
        // #4908 — the phrase starts at "target": the "to" of "up to two target
        // creatures you control" or "deals 3 damage to target nonblack
        // creature" does not end it.
        var m = NounPhraseEnd.Match(d, NounPhraseStart.Match(d).Length);
        return m.Success ? d[..m.Index] : d;
    }

    private static readonly Regex NounPhraseStart = new(
        @"^(?:.*?\btargets?\b|(?:each\s+of\s+)?up\s+to\s+\S+)", RegexOptions.CultureInvariant);

    private static readonly Regex NTargets = new(
        @"(?:\b(?:one|two|three|four|five|six|x|\d+)\s+targets\b|\bany\s+number\s+of\s+targets\b)(?!\s*\()",
        RegexOptions.CultureInvariant);

    /// <summary>CR 115.4 — "one or two targets", "each of three targets",
    /// "any number of targets" (with no noun) are each any target: a
    /// creature, player, planeswalker or battle.</summary>
    internal static bool NamesAnyTarget(string d) =>
        d.Contains("any target") || d.Contains("any other target") || NTargets.IsMatch(d);

    private static readonly string[] ColorWords = { "white", "blue", "black", "red", "green" };

    private static readonly Regex Word = new(@"[a-z]+(?:-[a-z]+)?", RegexOptions.CultureInvariant);

    /// <summary>
    /// CR 105.2 / 205 — the characteristic riders of a target's own words:
    /// colours ("black or red permanent"; "monocolored", "multicolored",
    /// "colorless"), colour exclusions ("nonblack"), card type, supertype
    /// and subtype exclusions ("nonartifact", "nonlegendary", "non-Vampire"),
    /// "legendary" / "basic", and "nontoken". Returns null when the
    /// description has none. Applies to a permanent, a card or a spell's card.
    /// </summary>
    internal static Func<ICard, bool>? CharacteristicRider(string? description)
    {
        var phrase = TargetNounPhrase(description);
        var words = Word.Matches(phrase).Select(m => m.Value).ToList();
        if (words.Count == 0) return null;

        var colors = words.Where(ColorWords.Contains).Select(ParseColor).ToList();
        var excludedColors = words.Where(w => w.StartsWith("non", StringComparison.Ordinal))
            .Select(StripNon).Where(ColorWords.Contains).Select(ParseColor).ToList();
        var mono = words.Contains("monocolored");
        var multi = words.Contains("multicolored");
        var colorless = words.Contains("colorless");

        var excludedTypes = new List<CardType>();
        var excludedSupertypes = new List<CardSupertype>();
        var excludedSubtypes = new List<CardSubtype>();
        var nontoken = false;
        foreach (var w in words.Where(w => w.StartsWith("non", StringComparison.Ordinal) && w.Length > 3))
        {
            var rest = StripNon(w);
            if (ColorWords.Contains(rest)) continue;
            if (rest == "token") { nontoken = true; continue; }
            // "nonland permanent" and "noncreature spell" are categories too;
            // excluding the type again is harmless.
            if (Enum.TryParse<CardType>(rest, ignoreCase: true, out var t)) excludedTypes.Add(t);
            else if (Enum.TryParse<CardSupertype>(rest, ignoreCase: true, out var st)) excludedSupertypes.Add(st);
            else if (Enum.TryParse<CardSubtype>(rest, ignoreCase: true, out var sub)) excludedSubtypes.Add(sub);
        }
        // #4908 — CR 205.2a: types named side by side ("artifact creature")
        // are all the object's; "creature token" is a token (CR 111.1).
        var together = TypesNamedTogether(description) is { Count: > 1 } several ? several : null;
        var token = words.Contains("token") || words.Contains("tokens");
        var requiredSupertypes = new List<CardSupertype>();
        if (words.Contains("legendary")) requiredSupertypes.Add(CardSupertype.Legendary);
        if (words.Contains("basic")) requiredSupertypes.Add(CardSupertype.Basic);

        if (colors.Count == 0 && excludedColors.Count == 0 && !mono && !multi && !colorless
            && excludedTypes.Count == 0 && excludedSupertypes.Count == 0 && excludedSubtypes.Count == 0
            && !nontoken && requiredSupertypes.Count == 0 && together is null && !token)
        {
            return null;
        }

        return c =>
        {
            var cs = CardColors.GetColors(c);
            var real = cs.Count(x => x is not (ManaColor.Colorless or ManaColor.Generic));
            if (colors.Count > 0 && !colors.Any(cs.Contains)) return false;
            if (excludedColors.Any(cs.Contains)) return false;
            if (mono && real != 1) return false;
            if (multi && real < 2) return false;
            if (colorless && real != 0) return false;
            if (excludedTypes.Any(t => HasCardType(c, t))) return false;
            if (excludedSupertypes.Any(c.HasSupertype)) return false;
            if (excludedSubtypes.Any(x => CurrentTypes.HasSubtype(c, x))) return false;
            if (nontoken && c is Permanent { IsToken: true }) return false;
            if (token && c is not Permanent { IsToken: true }) return false;
            if (together is not null && together.Any(t => !HasCardType(c, t))) return false;
            if (requiredSupertypes.Any(st => !c.HasSupertype(st))) return false;
            return true;
        };
    }

    private static readonly Regex CardManaValue = new(
        @"\b(?:card|cards|permanent|permanents|creature|creatures|artifact|artifacts|enchantment|enchantments|land|lands|planeswalker|planeswalkers)(?:\s+(?:you|an\s+opponent|opponents)\s+controls?|\s+you\s+don't\s+control)?(?:\s+in\s+(?:your|a|an\s+opponent's)\s+graveyards?)?\s+with\s+(?:different\s+)?mana\s+value\s+(\d+|x)(?:\s+or\s+(less|greater|more))?",
        RegexOptions.CultureInvariant);

    /// <summary>CR 202.3 — "creature card with mana value 3 or less",
    /// "permanent with mana value 2 or greater": the card's mana value. Null
    /// when the description has no such rider (spells: <see cref="SpellRider"/>).
    /// "Mana value X" (Kozilek's Command) reads <paramref name="x"/>, the X
    /// announced for the spell being cast (CR 601.2b, before its targets,
    /// 601.2c); with no X known yet the rider is not applied.</summary>
    internal static bool ReadsAnnouncedManaValue(string description) =>
        CardManaValue.Match(description.ToLowerInvariant()).Groups[1].Value == "x";

    internal static Func<ICard, bool>? CardManaValueRider(string? description, int? x = null)
    {
        var m = CardManaValue.Match((description ?? string.Empty).ToLowerInvariant());
        if (!m.Success) return null;
        int n;
        if (m.Groups[1].Value == "x") { if (x is not { } known) return null; n = known; }
        else if (!int.TryParse(m.Groups[1].Value, out n)) return null;
        var cmp = m.Groups[2].Value;
        return c =>
        {
            var mv = c is Card card ? card.ManaCostValue.TotalValue : ManaCost.Parse(c.ManaCost).TotalValue;
            return cmp switch
            {
                "less" => mv <= n,
                "greater" or "more" => mv >= n,
                _ => mv == n,
            };
        };
    }

    private static readonly Regex KeywordRider = new(
        @"\b(?:card|cards|permanent|permanents|creature|creatures|artifact|artifacts|enchantment|enchantments|planeswalker|planeswalkers)\s+(with|without)\s+(flying|reach|defender|trample|haste|deathtouch|lifelink|vigilance|first\s+strike|double\s+strike|menace|flash)\b",
        RegexOptions.CultureInvariant);

    /// <summary>CR 702 — "creature with flying", "attacking creature without
    /// flying": whether the permanent has the keyword. Null when the
    /// description has no such rider.</summary>
    internal static Func<ICard, bool>? KeywordAbilityRider(string? description)
    {
        var d = (description ?? string.Empty).ToLowerInvariant();
        var m = KeywordRider.Match(d);
        if (!m.Success) return null;
        var with = m.Groups[1].Value == "with";
        var keyword = Regex.Replace(m.Groups[2].Value, @"\s+", " ");
        // In a list of types the rider belongs to the word it follows:
        // "artifact, enchantment, or creature with flying" (Airship Crash)
        // is an artifact, an enchantment, or a creature with flying
        // (CR 115.1). A permanent of another listed type needs no keyword.
        var riderWord = Regex.Match(m.Value, @"^\w+").Value;
        var others = ListedTypes.Matches(d[..m.Index])
            .Select(x => x.Groups[1].Value)
            .Where(w => w != riderWord.TrimEnd('s'))
            .Select(w => Enum.Parse<CardType>(w, ignoreCase: true))
            .Distinct()
            .ToList();
        if (others.Count == 0) return c => HasKeyword(c, keyword) == with;
        return c => others.Any(x => CurrentTypes.HasType(c, x)) || HasKeyword(c, keyword) == with;
    }

    private static readonly Regex CounterWith = new(
        @"\bwith an? (\+1/\+1 |-1/-1 )?counter on it\b", RegexOptions.CultureInvariant);

    /// <summary>CR 122.1 — "creature with a +1/+1 counter on it", "creature you control with a counter on it": whether the
    /// permanent has a counter of that kind now ("a counter" is a counter of any kind). Null when the description has no such
    /// rider.</summary>
    internal static Func<ICard, bool>? CounterRider(string? description)
    {
        var m = CounterWith.Match((description ?? string.Empty).ToLowerInvariant());
        if (!m.Success) return null;
        Majik.Core.Counters.CounterType? kind = m.Groups[1].Value.Trim() switch
        {
            "+1/+1" => Majik.Core.Counters.CounterType.PlusOnePlusOne,
            "-1/-1" => Majik.Core.Counters.CounterType.MinusOneMinusOne,
            _ => null,
        };
        return c => c is Permanent p && (kind is { } k ? p.Counters.Count(k) > 0 : p.Counters.HasAny);
    }

    private static readonly Regex ListedTypes = new(
        @"\b(artifact|creature|enchantment|land|planeswalker)s?\s*(?:,|\bor\b)",
        RegexOptions.CultureInvariant);

    private static bool HasKeyword(ICard c, string keyword)
    {
        IEnumerable<string> keywords = c is Permanent { ActiveEffects: { } effects } p
            ? effects.Compute(p).Keywords
            : c.Abilities.OfType<Majik.Core.Abilities.KeywordAbility>().Select(k => k.Keyword);
        return keywords.Any(k => string.Equals(k, keyword, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The card a candidate is or carries (a spell's card), or null
    /// for a player or an ability.</summary>
    private static ICard? CardOf(object o) => o switch
    {
        Majik.Core.Spells.ISpell s => s.Card,
        ICard c => c,
        _ => null,
    };

    /// <summary>Whether <paramref name="o"/> meets the characteristic and
    /// mana value riders of <paramref name="description"/>. <paramref name="x"/>
    /// is the X announced for the spell being cast, when known.</summary>
    internal static bool MeetsCharacteristicRiders(object o, string? description, int? x = null)
    {
        if (!MeetsSingleTargetRider(o, description)) return false;
        if (CardOf(o) is not { } c) return true;
        if (CharacteristicRider(description) is { } chars && !chars(c)) return false;
        if (!MeetsStateRiders(o, c, description)) return false;
        if (o is not Majik.Core.Spells.ISpell && CardManaValueRider(description, x) is { } mv && !mv(c)) return false;
        if (o is not Majik.Core.Spells.ISpell && KeywordAbilityRider(description) is { } kw && !kw(c)) return false;
        if (o is not Majik.Core.Spells.ISpell && CounterRider(description) is { } counted && !counted(c)) return false;
        // #4403 — CR 205.3: a subtype named on a spell target ("target Aura
        // spell", "target Elf spell") is the spell's subtype, as on a permanent.
        if (SubtypeRider(description) is { } sub && !sub(c)) return false;
        if (o is not Majik.Core.Spells.ISpell && PowerToughnessRider(description) is { } pt && !pt(c)) return false;
        return true;
    }

    /// <summary>CR 205.3 — a creature or permanent subtype named by the
    /// target's own words ("target Assembly-Worker creature", "target Goblin",
    /// "target Aura"): the object has it now, through the layers (an animated
    /// Mishra's Factory is an Assembly-Worker, CR 613.1d). Null when the words
    /// name none.</summary>
    internal static Func<ICard, bool>? SubtypeRider(string? description)
    {
        var phrase = TargetNounPhrase(description);
        var required = Word.Matches(phrase).Select(m => m.Value)
            .Where(w => !w.StartsWith("non", StringComparison.Ordinal))
            .Select(w => Enum.TryParse<CardSubtype>(w.Replace("-", ""), ignoreCase: true, out var st) ? st : (CardSubtype?)null)
            .Where(st => st is not null)
            .Select(st => st!.Value)
            .ToList();
        if (required.Count == 0) return null;
        // "target Island or Swamp": any one of them.
        return c => required.Any(st => c is Permanent { ActiveEffects: { } fx } p
            ? fx.Compute(p).Subtypes.Contains(st)
            : CurrentTypes.HasSubtype(c, st));
    }

    private static readonly Regex PowerToughnessWith = new(
        @"\b(?:creatures?|creature\s+cards?)(?:\s+(?:an\s+opponent\s+controls|you\s+control|you\s+don't\s+control))?\s+with\s+(power\s+or\s+toughness|power\s+and\s+toughness|power|toughness)\s+(\d+)\s+or\s+(less|greater|more)\b",
        RegexOptions.CultureInvariant);
    private static readonly Regex PowerSlashToughness = new(
        @"\btarget\s+(\d+)/(\d+)\s+creatures?\b", RegexOptions.CultureInvariant);

    /// <summary>CR 208 — "creature with power 2 or less", "toughness 4 or
    /// greater", "target 1/1 creature": the creature's power and toughness
    /// now, through the layers. "Power or toughness 1 or less" (Warping Wail,
    /// #4369) needs either; "power and toughness" needs both. Null when the
    /// description has no such rider.</summary>
    internal static Func<ICard, bool>? PowerToughnessRider(string? description)
    {
        var d = (description ?? string.Empty).ToLowerInvariant();
        if (PowerSlashToughness.Match(d) is { Success: true } slash)
        {
            var (p, t) = (int.Parse(slash.Groups[1].Value), int.Parse(slash.Groups[2].Value));
            return c => PowerAndToughness(c) is { } pt && pt.Power == p && pt.Toughness == t;
        }
        if (PowerToughnessWith.Match(d) is not { Success: true } with) return null;
        var stat = Regex.Replace(with.Groups[1].Value, @"\s+", " ");
        var n = int.Parse(with.Groups[2].Value);
        var less = with.Groups[3].Value == "less";
        bool Meets(int v) => less ? v <= n : v >= n;
        return c => PowerAndToughness(c) is { } pt && stat switch
        {
            "power" => Meets(pt.Power),
            "toughness" => Meets(pt.Toughness),
            "power or toughness" => Meets(pt.Power) || Meets(pt.Toughness),
            _ => Meets(pt.Power) && Meets(pt.Toughness),
        };
    }

    private static (int Power, int Toughness)? PowerAndToughness(ICard c) => c switch
    {
        Permanent { ActiveEffects: { } fx } p when fx.Compute(p) is Majik.Core.Effects.CreatureCharacteristics cc => (cc.Power, cc.Toughness),
        // CR 208.1 / 604.3 — a creature card the layers do not reach (in a
        // graveyard, a hand): its own power and toughness.
        Permanent p when CurrentTypes.HasType(p, CardType.Creature)
            => (p.OffBattlefieldPower ?? p.GetEffectivePower(), p.OffBattlefieldToughness ?? p.GetEffectiveToughness()),
        _ => null,
    };

    private static bool HasCardType(ICard c, CardType t) => t switch
    {
        CardType.Creature when c is Permanent { Zone: Majik.Core.Zones.ZoneType.Battlefield } p => p.IsEffectivelyCreature(),
        CardType.Planeswalker when c is Permanent { Zone: Majik.Core.Zones.ZoneType.Battlefield } p => p.IsEffectivePlaneswalker(),
        // CR 613.1d — the types it has now, not the printed ones.
        _ => Majik.Core.Cards.CurrentTypes.HasType(c, t),
    };

    private static string StripNon(string w) => w.StartsWith("non-", StringComparison.Ordinal) ? w[4..] : w[3..];

    private static ManaColor ParseColor(string w) => Enum.Parse<ManaColor>(w, ignoreCase: true);

    private static readonly Regex PermanentTypeList = new(
        @"\b((?:artifact|creature|enchantment|land|planeswalker)s?(?:(?:,\s*(?:or\s+|and/or\s+)?|\s+or\s+|\s+and/or\s+)(?:artifact|creature|enchantment|land|planeswalker)s?)+)\b(?!\s+(?:spell|card|artifact|creature|enchantment|land|planeswalker))",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// CR 115.1 / 205.2a — "target artifact, creature, or planeswalker",
    /// "target artifact or creature", "target artifact, enchantment, or
    /// land": a permanent of any of the listed types. Null for a single type,
    /// for the two lists with their own categories ("creature or
    /// planeswalker", "artifact or enchantment"), and for lists of spells or
    /// cards.
    /// </summary>
    internal static IReadOnlyList<CardType>? PermanentTypes(string? description)
    {
        var phrase = TargetNounPhrase(description);
        if (phrase.Contains("player") || phrase.Contains("spell") || phrase.Contains("card")
            || phrase.Contains("graveyard") || phrase.Contains("opponent") && !phrase.Contains("control")) return null;
        var m = PermanentTypeList.Match(phrase);
        if (!m.Success) return null;
        var types = Regex.Matches(m.Groups[1].Value, @"artifact|creature|enchantment|land|planeswalker")
            .Select(x => Enum.Parse<CardType>(x.Value, ignoreCase: true))
            .Distinct()
            .ToList();
        if (types.Count < 2) return null;
        var set = types.ToHashSet();
        if (set.SetEquals(new[] { CardType.Creature, CardType.Planeswalker })
            || set.SetEquals(new[] { CardType.Artifact, CardType.Enchantment })) return null;
        return types;
    }
}
