using System.Text.RegularExpressions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.ValueObjects;

namespace Majik.Core.Mana;

/// <summary>
/// #4259 — a mana line's printed "Spend this mana only …" sentence read into the
/// <see cref="SpendRestriction"/> its mana carries (CR 106.4, 106.6). One reading
/// for every source whose mana is restricted: the text binder stamps it on the
/// mana abilities a restricted line adds, so the payment resolver withholds that
/// mana from any spell or ability the sentence does not name.
/// <para>
/// Read: "to cast &lt;spells&gt;" and "to activate abilities of &lt;sources&gt;" (either
/// order, joined by "or"), where a spell or source is described by card types,
/// subtypes, "legendary", "colorless", "multicolored", "noncreature", "of the
/// chosen type", "with mana value N or greater" and "with {X} in its mana cost".
/// Anything else (cast from a zone, kicked, foretell, face up, "pay a cost that
/// contains {C}") is not read: <see cref="Parse"/> returns null, and the binder
/// makes such mana pay nothing rather than pay everything
/// (<see cref="Unsupported"/>); <c>ManaSpendRestrictionClassTests</c> keeps every
/// implemented source with that wording on a shrink-only list.
/// </para>
/// </summary>
public static class PrintedSpendRestriction
{
    /// <summary>The sentence on a mana line, with Cavern of Souls' and Delighted
    /// Halfling's "and that spell can't be countered" rider (CR 701.5b).</summary>
    private static readonly Regex Sentence = new(
        @"\s*Spend\s+this\s+mana\s+only\s+(?<body>[^.]*?)(?<uncounterable>,\s*and\s+that\s+spell\s+can't\s+be\s+countered)?\.",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex ClauseSplit = new(
        @"\s*,?\s+or\s+(?:to\s+)?(?=(?:cast|activate)\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex AlternativeSplit = new(
        @"\s*,\s*or\s+|\s*,\s*|\s+and/or\s+|\s+or\s+|\s+and\s+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex ManaValueAtLeast = new(
        @"\s+with\s+mana\s+value\s+(?<n>\d+)\s+or\s+greater",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex WithX = new(
        @"\s+with\s+\{X\}\s+in\s+(?:its|their)\s+mana\s+costs?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex OfTheChosenType = new(
        @"\s+of\s+the\s+chosen\s+type",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex AbilityClause = new(
        @"^activate\s+(?:an\s+ability|abilities)(?:\s+of\s+(?<sources>.+))?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Whether <paramref name="line"/> carries a "Spend this mana only"
    /// sentence.</summary>
    public static bool IsRestricted(string? line) => line is not null && Sentence.IsMatch(line);

    /// <summary><paramref name="line"/> without its "Spend this mana only"
    /// sentence: the mana ability as printed, for the mana binders.</summary>
    public static string WithoutSentence(string line) => Sentence.Replace(line, string.Empty).Trim();

    /// <summary>The printed restriction of <paramref name="line"/> for mana made by
    /// <paramref name="source"/>, or null when the line has none or its wording is
    /// not read (see type docs).</summary>
    public static Printed? Parse(string line, ICard source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var m = Sentence.Match(line ?? string.Empty);
        if (!m.Success) return null;
        var body = m.Groups["body"].Value.Trim();
        if (!body.StartsWith("to ", StringComparison.OrdinalIgnoreCase)) return null;
        body = body[3..].Trim();

        var spellTests = new List<Func<ICard, bool>>();
        var abilityTests = new List<Func<ICard?, bool>>();
        var description = new List<string>();
        foreach (var clause in ClauseSplit.Split(body))
        {
            var c = clause.Trim();
            if (c.StartsWith("cast ", StringComparison.OrdinalIgnoreCase))
            {
                var phrase = c[5..].Trim();
                if (SpellAlternatives(phrase, source) is not { } alts) return null;
                spellTests.AddRange(alts);
                description.Add(StripArticle(phrase));
            }
            else if (AbilityClause.Match(c) is { Success: true } a)
            {
                if (!a.Groups["sources"].Success)
                {
                    abilityTests.Add(_ => true);
                    description.Add("an ability");
                    continue;
                }
                if (SourceAlternatives(a.Groups["sources"].Value.Trim(), source) is not { } alts) return null;
                abilityTests.AddRange(alts);
                description.Add("abilities of " + StripArticle(a.Groups["sources"].Value.Trim()));
            }
            else
            {
                return null;
            }
        }

        var spells = spellTests.ToArray();
        var abilities = abilityTests.ToArray();
        var restriction = new SpendRestriction(
            string.Join(" or ", description),
            spell => spells.Any(t => t(spell.Card)),
            abilities.Length == 0 ? null : ctx => abilities.Any(t => t(ctx.AbilitySource)));
        return new Printed(restriction, m.Groups["uncounterable"].Success);
    }

    /// <summary>Mana whose printed restriction is not read pays for nothing: a
    /// restricted line never makes unrestricted mana (CR 106.4).</summary>
    public static SpendRestriction Unsupported(string line) =>
        new("nothing the engine can check (" + WithoutArticleSentence(line) + ")", _ => false);

    /// <summary>The restriction and whether the spell it pays for can't be
    /// countered (CR 701.5b).</summary>
    public sealed record Printed(SpendRestriction Restriction, bool Uncounterable)
    {
        /// <summary>The provenance reaction for the "can't be countered" rider:
        /// the spell this mana paid for is marked as it is cast. The restriction
        /// already limits which spells the mana pays for.</summary>
        public Action<ICard?>? Reaction => Uncounterable ? MarkUncounterable : null;
    }

    private static void MarkUncounterable(ICard? spentOn)
    {
        if (spentOn is Card card) card.MarkPendingCastUncounterable();
    }

    private static string WithoutArticleSentence(string line)
    {
        var m = Sentence.Match(line);
        return m.Success ? m.Value.Trim().TrimEnd('.') : line.Trim();
    }

    private static string StripArticle(string phrase) =>
        Regex.Replace(phrase, @"^(?:an?|the)\s+", string.Empty, RegexOptions.IgnoreCase);

    // "a creature spell of the chosen type", "creature spells with mana value 4
    // or greater or creature spells with {X} in their mana costs", "an instant
    // or sorcery spell", "colorless Eldrazi spells".
    private static List<Func<ICard, bool>>? SpellAlternatives(string phrase, ICard source)
    {
        // "N or greater" is one qualifier, not two alternatives.
        phrase = ManaValueAtLeast.Replace(phrase, " with mana value ${n}+");
        var parts = AlternativeSplit.Split(phrase).Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
        var result = new List<Func<ICard, bool>>();
        var anyQualifier = false;
        var anyBare = false;
        foreach (var part in parts)
        {
            var tests = new List<Func<ICard, bool>>();
            var words = part;
            if (Regex.Match(words, @"\s+with\s+mana\s+value\s+(?<n>\d+)\+", RegexOptions.IgnoreCase) is { Success: true } mv)
            {
                var n = int.Parse(mv.Groups["n"].Value, System.Globalization.CultureInfo.InvariantCulture);
                tests.Add(card => Majik.Core.Rules.SpellManaValue.Of(card) >= n); // CR 202.3
                words = words.Remove(mv.Index, mv.Length);
                anyQualifier = true;
            }
            if (WithX.Match(words) is { Success: true } x)
            {
                tests.Add(card => ManaCost.Parse(card.ManaCost).HasX); // CR 107.3
                words = words.Remove(x.Index, x.Length);
                anyQualifier = true;
            }
            if (OfTheChosenType.Match(words) is { Success: true } chosen)
            {
                tests.Add(card => IsOfChosenType(card, source));
                words = words.Remove(chosen.Index, chosen.Length);
                anyQualifier = true;
            }
            var tokens = words.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
            if (tokens.Count > 0 && tokens[0] is "a" or "an" or "A" or "An") tokens.RemoveAt(0);
            var hasNoun = tokens.Count > 0 && tokens[^1].Equals("spell", StringComparison.OrdinalIgnoreCase)
                || tokens.Count > 0 && tokens[^1].Equals("spells", StringComparison.OrdinalIgnoreCase);
            if (hasNoun) tokens.RemoveAt(tokens.Count - 1);
            else anyBare = true;
            foreach (var token in tokens)
            {
                if (Characteristic(token) is not { } test) return null;
                tests.Add(test);
            }
            result.Add(card => tests.All(t => t(card)));
        }
        // "artifact or creature spells with …": a qualifier would bind only the
        // last alternative; not read.
        if (anyBare && anyQualifier) return null;
        return result.Count == 0 ? null : result;
    }

    // "creatures", "creature sources", "a creature source of the chosen type",
    // "land sources", "colorless Eldrazi", "an artifact source".
    private static List<Func<ICard?, bool>>? SourceAlternatives(string phrase, ICard source)
    {
        var result = new List<Func<ICard?, bool>>();
        foreach (var part in AlternativeSplit.Split(phrase).Select(p => p.Trim()).Where(p => p.Length > 0))
        {
            var tests = new List<Func<ICard, bool>>();
            var words = part;
            if (OfTheChosenType.Match(words) is { Success: true } chosen)
            {
                tests.Add(card => IsOfChosenType(card, source));
                words = words.Remove(chosen.Index, chosen.Length);
            }
            var tokens = words.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
            if (tokens.Count > 0 && tokens[0] is "a" or "an" or "A" or "An") tokens.RemoveAt(0);
            if (tokens.Count > 0 && tokens[^1] is "source" or "sources") tokens.RemoveAt(tokens.Count - 1);
            if (tokens.Count == 0) return null;
            foreach (var token in tokens)
            {
                if (Characteristic(token) is not { } test) return null;
                tests.Add(test);
            }
            result.Add(card => card is not null && tests.All(t => t(card)));
        }
        return result.Count == 0 ? null : result;
    }

    // CR 205.3m, 614.12: the creature type chosen as the source entered. While a
    // source chooses no type in a game (#4160: Cavern of Souls, Unclaimed
    // Territory, Secluded Courtyard), its mana keeps the rest of its restriction
    // (a creature spell) and no type refinement.
    private static bool IsOfChosenType(ICard card, ICard source)
    {
        if (CreatureTypes.ChosenFor(source) is not { } name) return true;
        return CreatureTypes.ToSubtype(name) is { } subtype && card.HasSubtype(subtype);
    }

    /// <summary>One word of a spell or source description as a test of the
    /// object's characteristics, or null when the word is not read.</summary>
    private static Func<ICard, bool>? Characteristic(string word)
    {
        var w = word.Trim();
        switch (w.ToLowerInvariant())
        {
            case "colorless": return card => CardColors.GetColors(card).Count == 0;      // CR 105.2c
            case "multicolored": return card => CardColors.GetColors(card).Count >= 2;   // CR 105.4
            case "legendary": return card => card.HasSupertype(CardSupertype.Legendary); // CR 205.4d
            case "noncreature": return card => !card.HasType(CardType.Creature);
        }
        foreach (var form in Singulars(w))
        {
            if (Enum.TryParse<CardType>(form, ignoreCase: true, out var type) && Enum.IsDefined(type))
                return card => card.HasType(type);
            if (Enum.TryParse<CardSubtype>(form, ignoreCase: true, out var subtype) && Enum.IsDefined(subtype)
                && !int.TryParse(form, out _))
                return card => card.HasSubtype(subtype);
        }
        return null;
    }

    private static IEnumerable<string> Singulars(string word)
    {
        yield return word;
        if (word.EndsWith("ies", StringComparison.OrdinalIgnoreCase)) yield return word[..^3] + "y";
        if (word.EndsWith("ves", StringComparison.OrdinalIgnoreCase)) yield return word[..^3] + "f";
        if (word.EndsWith("s", StringComparison.OrdinalIgnoreCase)) yield return word[..^1];
    }
}
