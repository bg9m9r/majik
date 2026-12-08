using System.Text.RegularExpressions;
using Majik.Core.Abilities;

namespace Majik.Core.CardData.Parsing;

/// <summary>
/// One keyword ability printed on a card (CR 702): its printed name, the
/// printed parameter text after the name ("{2}" for Ward {2}, "from Demons
/// and from Dragons" for protection, "—Pay 3 life" for Ward—Pay 3 life), and
/// the number when the parameter is one (Modular 1, Annihilator 2, Ward {2}).
/// </summary>
public sealed record PrintedKeyword(string Name, string? Parameter, int? Arg)
{
    /// <summary>The keyword as printed: name and parameter.</summary>
    public string Printed => Parameter is null ? Name
        : Parameter.StartsWith('—') ? Name + Parameter
        : Name + " " + Parameter;
}

/// <summary>
/// #3839 — the keyword abilities a card prints, read from its oracle text.
/// CR 702.1: keyword abilities are printed on lines of their own, alone or
/// separated by commas (or semicolons when a keyword has a cost). A line is
/// a keyword line only when every part of it is a CR 702 keyword with an
/// allowed parameter, so a sentence that merely starts with a keyword
/// ("Flying creatures you control get +1/+1") is not one. Reminder text is
/// ignored. Lines under a level band or a station threshold (CR 711, 721)
/// apply only conditionally, so reading stops there.
/// </summary>
public static class PrintedKeywordLines
{
    private static readonly string[] NamesLongestFirst = KeywordNames.All
        .OrderByDescending(n => n.Length).ToArray();

    private static readonly Regex Reminder = new(@"\s*\([^()]*\)", RegexOptions.Compiled);
    private static readonly Regex Number = new(@"^ (\d+|X)$", RegexOptions.Compiled);
    private static readonly Regex NumberThenCost = new(@"^ (\d+)\s?—.+$", RegexOptions.Compiled);
    // CR 702.77a — "Reinforce X—{X}{G}{G}": the number is the X of the cost.
    private static readonly Regex ReinforceX = new(@"^ X\s?—.+$", RegexOptions.Compiled);
    private static readonly Regex Cost = new(@"^ ?(\{[^}]+\})+( and/or (\{[^}]+\})+)?$", RegexOptions.Compiled);
    private static readonly Regex DashText = new(@"^\s?—\s?.+$", RegexOptions.Compiled);
    private static readonly Regex Cycling = new(@"^(?<name>(?:[A-Za-z]+ )?[A-Za-z]+cycling) (?<cost>(\{[^}]+\})+)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex SingleGeneric = new(@"^\{(\d+)\}$", RegexOptions.Compiled);
    private static readonly Regex ConditionalSection = new(@"^(LEVEL \d|STATION \d|\{[^}]*\}(\{[^}]*\})*: Level \d)",
        RegexOptions.Compiled);

    /// <summary>Keywords whose parameter is a quality phrase (CR 702.11, 702.16, 702.41, 702.47, 702.72, 702.167, 702.5).</summary>
    private static readonly Dictionary<string, Regex> Qualified = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Protection"] = new(@"^ from .+$", RegexOptions.Compiled),
        ["Hexproof"] = new(@"^ from .+$", RegexOptions.Compiled),
        ["Affinity"] = new(@"^ for .+$", RegexOptions.Compiled),
        ["Splice"] = new(@"^ onto .+$", RegexOptions.Compiled),
        ["Champion"] = new(@"^ an? .+$", RegexOptions.Compiled),
        ["Craft"] = new(@"^ with .+$", RegexOptions.Compiled),
        ["Enchant"] = new(@"^ .+$", RegexOptions.Compiled),
        ["Equip"] = new(@"^ [^{—]+ ?(\{[^}]+\})+$", RegexOptions.Compiled),
    };

    /// <summary>The keywords <paramref name="oracleText"/> prints, in order.</summary>
    public static IReadOnlyList<PrintedKeyword> Parse(string? oracleText)
    {
        if (string.IsNullOrWhiteSpace(oracleText)) return Array.Empty<PrintedKeyword>();
        var result = new List<PrintedKeyword>();
        foreach (var raw in oracleText.Split('\n'))
        {
            var line = Reminder.Replace(raw, "").Trim();
            if (line.Length == 0) continue;
            if (ConditionalSection.IsMatch(line)) break;
            if (TryParseLine(line, out var keywords)) result.AddRange(keywords);
        }
        return result;
    }

    private static bool TryParseLine(string line, out List<PrintedKeyword> keywords)
    {
        keywords = new List<PrintedKeyword>();
        // A dash form ends at its full stop ("Ward—Pay 3 life.").
        if (line.EndsWith('.') && line.Contains('—')) line = line[..^1];
        // A keyword with a dash takes the whole line as its cost, commas
        // included ("Escape—{2}{R}{R}, Exile three other cards from your graveyard").
        foreach (var name in NamesLongestFirst)
        {
            if (line.Length > name.Length && line[name.Length] == '—'
                && line.StartsWith(name, StringComparison.OrdinalIgnoreCase))
            {
                keywords.Add(new PrintedKeyword(name, line[name.Length..], null));
                return true;
            }
        }
        foreach (var part in SplitParts(line))
        {
            if (!TryParsePart(part, out var keyword)) return false;
            keywords.Add(keyword);
        }
        return keywords.Count > 0;
    }

    /// <summary>Split at ", " and "; " outside braces.</summary>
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

    private static bool TryParsePart(string part, out PrintedKeyword keyword)
    {
        keyword = null!;
        if (part.Length == 0) return false;

        var cycling = Cycling.Match(part);
        if (cycling.Success)
        {
            var name = cycling.Groups["name"].Value;
            keyword = new PrintedKeyword(char.ToUpperInvariant(name[0]) + name[1..].ToLowerInvariant(),
                cycling.Groups["cost"].Value, null);
            return true;
        }

        foreach (var name in NamesLongestFirst)
        {
            if (!part.StartsWith(name, StringComparison.OrdinalIgnoreCase)) continue;
            var tail = part[name.Length..];
            if (tail.Length > 0 && tail[0] is not (' ' or '—' or '{')) continue;

            if (tail.Length == 0)
            {
                keyword = new PrintedKeyword(name, null, null);
                return true;
            }
            if (Qualified.TryGetValue(name, out var qualifier) && qualifier.IsMatch(tail))
            {
                // "Hexproof from black" is not hexproof (CR 702.11d): the
                // quality is part of the keyword's name, as KeywordNames spells it.
                keyword = name is "Protection" or "Hexproof"
                    ? new PrintedKeyword(name + tail, null, null)
                    : new PrintedKeyword(name, tail.Trim(), null);
                return true;
            }
            var number = Number.Match(tail);
            if (number.Success)
            {
                keyword = new PrintedKeyword(name, number.Groups[1].Value,
                    int.TryParse(number.Groups[1].Value, out var n) ? n : null);
                return true;
            }
            var numberThenCost = NumberThenCost.Match(tail);
            if (numberThenCost.Success)
            {
                keyword = new PrintedKeyword(name, tail.Trim(), int.Parse(numberThenCost.Groups[1].Value));
                return true;
            }
            if (name == "Reinforce" && ReinforceX.IsMatch(tail))
            {
                keyword = new PrintedKeyword(name, tail.Trim(), null);
                return true;
            }
            if (Cost.IsMatch(tail))
            {
                var cost = tail.Trim();
                // Ward {2}: the engine reads the generic amount off the marker
                // (CR 702.21a). Other keyword costs keep only their text.
                int? arg = name == "Ward" && SingleGeneric.Match(cost) is { Success: true } g
                    ? int.Parse(g.Groups[1].Value) : null;
                keyword = new PrintedKeyword(name, cost, arg);
                return true;
            }
            if (DashText.IsMatch(tail))
            {
                keyword = new PrintedKeyword(name, "—" + tail.Trim().TrimStart('—').Trim(), null);
                return true;
            }
            return false;
        }
        return false;
    }
}
