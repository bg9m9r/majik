using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Majik.Core.CardText;

/// <summary>
/// The row of a printed ability (line-shape proof design, 2.1 "Row"): the text with only the card's own name, numbers
/// and mana costs normalised, and the splitting of a line into its rows. Every other difference in wording is a row of
/// its own. X is not a number: "deals X damage" and "deals 3 damage" are two rows, and a cost with {X} keeps it (step L8).
/// </summary>
public static class RowNormaliser
{
    private const char Open = '\u0001', Close = '\u0002';

    // One or more mana symbols in a row: a cost ({2}{R}, {X}, {W/P}, {2/W}).
    private static readonly Regex ManaRun = new(@"(?<!\})(?:\{(?:\d+|[WUBRGCSX]|[WUBRGC2]/[WUBRGCP](?:/P)?)\})+", RegexOptions.Compiled);

    // One symbol of such a run.
    private static readonly Regex ManaSymbol = new(@"\{[^}]+\}", RegexOptions.Compiled);

    // What a mana ability adds is not a cost: "Add {R}{G}", "Add {W} or {U}" keep their symbols.
    private static readonly Regex Produced = new(@"(?<=\b[Aa]dd )(?:\{[^}]+\}|, | or | and )+", RegexOptions.Compiled);

    // Digits and spelled-out numbers ("two", "three") are numbers: "Draw two cards" and "draw three cards" are one row.
    // A bare X is not: it is a variable the card defines, and a row of its own (L8).
    private static readonly Regex Number = new(
        @"(?:\d+|\b(?:one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|thirteen|fourteen|fifteen|sixteen|seventeen|eighteen|nineteen|twenty)\b)(?![^\u0001\u0002]*\u0002)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>The row of a printed ability: the card's own names, numbers and mana costs replaced by <c>~</c>, <c>N</c> and <c>{M}</c>.</summary>
    public static string Normalise(string line, IEnumerable<string> ownNames) => Normalise(line, ownNames, null);

    /// <summary>The values a row has in place of its <c>N</c> and <c>{M}</c>, as printed on this line: the mana costs first, then the
    /// numbers, in order. The inventory of a row lists each distinct set of them (10.2).</summary>
    public static IReadOnlyList<string> Parameters(string line, IEnumerable<string> ownNames)
    {
        var values = new List<string>();
        Normalise(line, ownNames, values);
        return values;
    }

    private static string Normalise(string line, IEnumerable<string> ownNames, List<string>? values)
    {
        var text = line.Replace('\t', ' ').Trim();
        foreach (var name in ownNames.Where(n => n.Length > 0).Distinct().OrderByDescending(n => n.Length).ThenBy(n => n, StringComparer.Ordinal))
            text = text.Replace(name, "~", StringComparison.Ordinal);
        text = Produced.Replace(text, m => m.Value.Replace('{', Open).Replace('}', Close));
        text = ManaRun.Replace(text, m =>
        {
            var cost = Cost(m);
            if (values is not null && cost.Contains("{M}", StringComparison.Ordinal)) values.Add(m.Value);
            return cost;
        });
        text = Number.Replace(text, m =>
        {
            values?.Add(m.Value);
            return "N";
        });
        return text.Replace(Open, '{').Replace(Close, '}');
    }

    // A cost: each {X} stays, every other run of symbols is one {M} ("{2}{R}" is {M}; "{X}{R}" is {X}{M}; "{X}{X}" stays).
    private static string Cost(Match run)
    {
        var text = new StringBuilder();
        var other = false;
        foreach (Match symbol in ManaSymbol.Matches(run.Value))
        {
            if (symbol.Value == "{X}")
            {
                text.Append("{X}");
                other = false;
            }
            else if (!other)
            {
                text.Append("{M}");
                other = true;
            }
        }
        return text.ToString();
    }

    /// <summary>The short stable id of a row (or of any text).</summary>
    public static string RowId(string row) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(row)), 0, 6).ToLowerInvariant();

    /// <summary>
    /// The abilities of a paragraph: a keyword list ("Flying, lifelink"; CR 702.1) is one ability per keyword, a "from"
    /// tail stays with its keyword ("Protection from red, from blue"); any other paragraph is one ability. Each keyword is
    /// done when the line is proved, since a done record proves the line.
    /// </summary>
    public static IReadOnlyList<string> Abilities(string paragraph)
    {
        var keywords = OracleLines.Classify(paragraph, false).Count(l => l.Kind == LineKind.Keyword && l.Keyword is not null);
        if (keywords < 2) return [paragraph];
        var pieces = new List<string>();
        foreach (var piece in paragraph.TrimEnd('.').Split([", ", "; "], StringSplitOptions.RemoveEmptyEntries))
        {
            if (piece.StartsWith("from ", StringComparison.Ordinal) && pieces.Count > 0) pieces[^1] += ", " + piece;
            else pieces.Add(char.ToUpperInvariant(piece[0]) + piece[1..]);
        }
        return pieces.Count == keywords ? pieces : [paragraph];
    }

    /// <summary>One row of a printed line, with the paragraph it comes from (its kind is read from that paragraph) and its section.
    /// <see cref="Text"/> is the normalised paragraph; <see cref="Row"/> is the row of the catalog: the same with its section in front.</summary>
    public sealed record LineRow(string Text, string Paragraph, LineSection Section)
    {
        public string Row => WithSection(Text, Section);
    }

    /// <summary>The row with its section in front (L8), where the section sets the meaning of the text: a mode of a modal spell
    /// ("[mode] Destroy target artifact."), a line in a level band of a leveler ("[level N+] Flying") and a line under a
    /// Class level ("[class level N] ..."). A chapter, a case and a per-mode cost already carry theirs in the text.</summary>
    public static string WithSection(string text, LineSection section) => section.Kind switch
    {
        SectionKind.Mode => "[mode] " + text.TrimStart('•', ' '),
        SectionKind.LevelBand => $"[level {Normalise(section.Label, [])}] " + text,
        SectionKind.ClassLevel => $"[class level {Normalise(section.Label, [])}] " + text,
        _ => text,
    };

    /// <summary>The distinct rows of a line, in order: for each part (a line's one paragraph, or a modal line's header and
    /// each mode) its abilities, normalised against the card's own names.</summary>
    public static IReadOnlyList<LineRow> Rows(PrintedLine line, IEnumerable<string> ownNames)
    {
        var names = ownNames as IReadOnlyCollection<string> ?? ownNames.ToList();
        var rows = new List<LineRow>();
        foreach (var part in line.Parts)
            foreach (var ability in Abilities(part.Text))
            {
                var text = Normalise(ability, names);
                if (rows.All(r => r.Text != text || r.Section != part.Section)) rows.Add(new LineRow(text, part.Text, part.Section));
            }
        return rows;
    }
}
