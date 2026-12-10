using System.Text.RegularExpressions;
using Majik.Core.CardData;
using Majik.Core.CardData.Parsing;
using Majik.Core.Cards.Types;

namespace Majik.Core.CardText;

/// <summary>
/// A printed line made only of the keyword abilities a card is activated with from its owner's hand or graveyard
/// (CR 113.6, 602.2): cycling, typecycling (CR 702.29), transmute (702.53), reinforce (702.77), unearth (702.84),
/// embalm (702.128), eternalize (702.129) and scavenge (702.97), each with a cost of mana, "Pay N life" or "Discard a
/// card". A line of one plain "Cycling {cost}" or "Cycling—Pay N life." is the cycling family's
/// (<see cref="CyclingFamily"/>), not this family's: one line, one reader. The citation joins the keywords of the line
/// with "+", each as <c>family:unearth({1}{B})</c>, <c>family:typecycling(Swampcycling;{2})</c>,
/// <c>family:reinforce(1;{1}{W})</c> or <c>family:eternalize({2}{W}{W};Discard a card)</c>. The parameters of a citation are the
/// keywords' (<see cref="LineReading.Parameters"/> is the whole citation after "family:").
/// </summary>
public sealed class ZoneKeywordFamily() : WholeLineFamily(
    "zone-keyword", ["cycling", "typecycling", "transmute", "reinforce", "unearth", "embalm", "eternalize", "scavenge"],
    ["CR 113.6", "CR 602.2", "CR 702.29", "CR 702.53", "CR 702.77", "CR 702.84", "CR 702.97", "CR 702.128", "CR 702.129"])
{
    private const string Cycling = "Cycling";
    private const string Typecycling = "Typecycling";
    private const string Reinforce = "Reinforce";

    private static readonly string[] Plain = ["Cycling", "Transmute", "Unearth", "Embalm", "Eternalize", "Scavenge"];

    private static readonly CyclingFamily BareCycling = new();

    private static readonly Regex TypedCycling = new(
        @"^(?<name>(?:[A-Za-z]+ )?[A-Za-z]+cycling) (?<cost>(?:\{[^}]+\})+)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex PlainCost = new(@"^(?<name>[A-Z][a-z]+) (?<cost>(?:\{[^}]+\})+)$", RegexOptions.CultureInvariant);

    private static readonly Regex ReinforcePart = new(@"^Reinforce (?<n>\d+|X)—(?<cost>.+)$", RegexOptions.CultureInvariant);

    private static readonly Regex ManaSymbols = new(@"^(?:\{(?!E\}|T\}|Q\})[^}]+\})+$", RegexOptions.CultureInvariant);

    private static readonly Regex PayLife = new(@"^Pay (\d+) life$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private const string CyclingSuffix = "cycling";

    /// <summary>The family a printed keyword name belongs to ("Unearth", "Swampcycling"); null for any other name.</summary>
    public static string? KeywordOf(string name) =>
        Plain.Contains(name, StringComparer.Ordinal) || name == Reinforce ? name
        : name.Length > CyclingSuffix.Length && name.EndsWith(CyclingSuffix, StringComparison.OrdinalIgnoreCase) ? Typecycling : null;

    /// <summary>The keywords <paramref name="text"/> prints, when it is wholly made of them with costs this family reads
    /// and is not the cycling family's; else null.</summary>
    public IReadOnlyList<PrintedKeyword>? ReadKeywords(CardEntity? card, string text)
    {
        var line = LineText.Bare(text);
        if (line.EndsWith('.') && line.Contains('—', StringComparison.Ordinal)) line = line[..^1];
        if (line.Length == 0) return null;
        var keywords = new List<PrintedKeyword>();

        // A keyword with a dash takes the whole line as its cost, commas included.
        foreach (var name in Plain)
        {
            if (line.Length > name.Length && line[name.Length] == '—' && line.StartsWith(name, StringComparison.Ordinal))
            {
                keywords.Add(new PrintedKeyword(name, line[name.Length..], null));
                return Accept(card, text, keywords);
            }
        }

        var first = true;
        foreach (var part in SplitParts(line))
        {
            var keyword = ReadPart(part, first);
            if (keyword is null) return null;
            keywords.Add(keyword);
            first = false;
        }
        return Accept(card, text, keywords);
    }

    private IReadOnlyList<PrintedKeyword>? Accept(CardEntity? card, string text, List<PrintedKeyword> keywords)
    {
        if (keywords.Count == 0 || keywords.Any(k => !Builds(k))) return null;
        // One plain cycling line is the cycling family's.
        if (keywords.Count == 1 && keywords[0].Name == Cycling && BareCycling.Read(card, text) is not null) return null;
        return keywords;
    }

    // The first keyword of a line is capitalised, the next ones are not (a printed list is templated so).
    private static PrintedKeyword? ReadPart(string part, bool first)
    {
        if (part.Length == 0 || char.IsUpper(part[0]) != first) return null;
        if (TypedCycling.Match(part) is { Success: true } typed && !typed.Groups["name"].Value.Equals(Cycling, StringComparison.OrdinalIgnoreCase))
        {
            var name = typed.Groups["name"].Value;
            return new PrintedKeyword(char.ToUpperInvariant(name[0]) + name[1..].ToLowerInvariant(), typed.Groups["cost"].Value, null);
        }
        if (!first) return null;
        if (ReinforcePart.Match(part) is { Success: true } reinforce)
            return new PrintedKeyword(Reinforce, part[(Reinforce.Length + 1)..], int.TryParse(reinforce.Groups["n"].Value, out var n) ? n : null);
        return PlainCost.Match(part) is { Success: true } plain && Plain.Contains(plain.Groups["name"].Value)
            ? new PrintedKeyword(plain.Groups["name"].Value, plain.Groups["cost"].Value, null) : null;
    }

    // Split at ", " and "; " outside braces.
    private static IEnumerable<string> SplitParts(string line)
    {
        var depth = 0;
        var start = 0;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (ch == '{') depth++;
            else if (ch == '}') depth--;
            else if (depth == 0 && (ch == ',' || ch == ';') && i + 1 < line.Length && line[i + 1] == ' ')
            {
                yield return line[start..i].Trim();
                start = i + 2;
            }
        }
        yield return line[start..].Trim();
    }

    /// <summary>Whether the family reads the costs of this keyword (mana, "Pay N life", "Discard a card"), as the engine
    /// builds the ability from them.</summary>
    private static bool Builds(PrintedKeyword keyword)
    {
        if (KeywordOf(keyword.Name) is not { } family || keyword.Parameter is not { } parameter) return false;
        if (family == Reinforce)
        {
            if (ReinforcePart.Match(keyword.Name + " " + parameter) is not { Success: true } m || !CostsOf(m.Groups["cost"].Value, out var costs)) return false;
            return m.Groups["n"].Value != "X" || costs.Any(c => c.Contains("{X}", StringComparison.Ordinal));
        }
        if (!CostsOf(parameter, out var list)) return false;
        return family switch
        {
            Cycling => list.Count == 1,
            Typecycling => list.Count == 1 && QualityOf(keyword.Name),
            _ => true,
        };
    }

    // "{2}{B}", "—Pay 2 life", "—{2}{W}{W}, Discard a card".
    private static bool CostsOf(string text, out List<string> costs)
    {
        costs = [];
        foreach (var part in text.Trim().TrimStart('—').TrimEnd('.').Split(", ", StringSplitOptions.TrimEntries))
        {
            if (!ManaSymbols.IsMatch(part) && !PayLife.IsMatch(part) && !part.Equals("Discard a card", StringComparison.OrdinalIgnoreCase)) return false;
            costs.Add(part);
        }
        return costs.Count > 0;
    }

    // CR 702.29e — "[Type]cycling": each word of the quality is a supertype, a card type or a subtype.
    private static bool QualityOf(string typedKeyword)
    {
        var words = typedKeyword[..^CyclingSuffix.Length].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length > 0 && words.All(w => w.All(char.IsLetter)
            && (Enum.TryParse<CardSupertype>(w, ignoreCase: true, out _) || Enum.TryParse<CardType>(w, ignoreCase: true, out _)
                || Enum.TryParse<CardSubtype>(w, ignoreCase: true, out _)));
    }

    /// <summary>The citation of one keyword: <c>unearth({1}{B})</c>, <c>typecycling(Swampcycling;{2})</c>.</summary>
    public static string CiteKeyword(PrintedKeyword keyword)
    {
        var parameter = (keyword.Parameter ?? "").TrimStart('—').Replace(", ", ";", StringComparison.Ordinal).Replace("—", ";", StringComparison.Ordinal);
        return KeywordOf(keyword.Name) == Typecycling ? $"typecycling({keyword.Name};{parameter})" : $"{keyword.Name.ToLowerInvariant()}({parameter})";
    }

    protected override LineReading? ReadLine(string text, CardEntity? card) =>
        ReadKeywords(card, text) is { } keywords ? new LineReading(Name, string.Join("+", keywords.Select(CiteKeyword))) : null;

    public override string Cite(LineReading node) => CardRecords.FamilyProofPrefix + node.Parameters;

    public override LineReading? Uncite(string citation, CardEntity? card = null)
    {
        if (!citation.StartsWith(CardRecords.FamilyProofPrefix, StringComparison.Ordinal)) return null;
        var reading = new LineReading(Name, citation[CardRecords.FamilyProofPrefix.Length..]);
        return PrintLine(reading) is null ? null : reading;
    }

    protected override string? PrintLine(LineReading reading)
    {
        var cited = reading.Parameters.Split('+');
        var printed = new List<PrintedKeyword>();
        foreach (var part in cited)
        {
            var open = part.IndexOf('(');
            if (!part.EndsWith(')') || open <= 0) return null;
            var family = part[..open];
            var parameters = part[(open + 1)..^1];
            if (!CitationNames.Contains(family)) return null;
            var keyword = KeywordOfCitation(family, parameters);
            if (keyword is null || !Builds(keyword)) return null;
            printed.Add(keyword);
        }
        if (printed.Count == 0) return null;
        return Print(printed);
    }

    // The keyword a citation names, with its printed parameter.
    private static PrintedKeyword? KeywordOfCitation(string family, string parameters)
    {
        string Name(string f) => char.ToUpperInvariant(f[0]) + f[1..];
        switch (family)
        {
            case "typecycling":
            {
                var split = parameters.Split(';');
                return split.Length == 2 && KeywordOf(split[0]) == Typecycling ? new PrintedKeyword(split[0], split[1], null) : null;
            }
            case "reinforce":
            {
                var split = parameters.Split(';', 2);
                return split.Length == 2 ? new PrintedKeyword(Reinforce, $"{split[0]}—{split[1]}", int.TryParse(split[0], out var n) ? n : null) : null;
            }
            default:
            {
                var costs = parameters.Split(';');
                var single = costs.Length == 1 && ManaSymbols.IsMatch(costs[0]);
                return new PrintedKeyword(Name(family), single ? costs[0] : "—" + string.Join(", ", costs), null);
            }
        }
    }

    private static string? Print(List<PrintedKeyword> keywords)
    {
        if (keywords.Any(k => k.Parameter!.StartsWith('—')))
            return keywords.Count == 1 && keywords[0].Name != Reinforce ? keywords[0].Name + keywords[0].Parameter + "." : null;
        return string.Join(", ", keywords.Select((k, i) =>
        {
            var text = k.Name == Reinforce ? $"Reinforce {k.Parameter}" : $"{k.Name} {k.Parameter}";
            return i == 0 ? text : char.ToLowerInvariant(text[0]) + text[1..];
        }));
    }
}
