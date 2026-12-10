using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Majik.Core.CardText;

/// <summary>
/// The row of a printed ability (line-shape proof design, 2.1 "Row"): the text with only the card's own name, numbers
/// and mana costs normalised, and the splitting of a line into its rows. Every other difference in wording is a row of
/// its own; X is a number here as it is in the catalog today (step L8 fixes that).
/// </summary>
public static class RowNormaliser
{
    private const char Open = '\u0001', Close = '\u0002';

    // One or more mana symbols in a row: a cost ({2}{R}, {X}, {W/P}, {2/W}).
    private static readonly Regex ManaRun = new(@"(?<!\})(?:\{(?:\d+|[WUBRGCSX]|[WUBRGC2]/[WUBRGCP](?:/P)?)\})+", RegexOptions.Compiled);

    // What a mana ability adds is not a cost: "Add {R}{G}", "Add {W} or {U}" keep their symbols.
    private static readonly Regex Produced = new(@"(?<=\b[Aa]dd )(?:\{[^}]+\}|, | or | and )+", RegexOptions.Compiled);

    // Digits, spelled-out numbers ("two", "three") and a bare X are all numbers: "Draw two cards" and "draw three cards" are one row.
    private static readonly Regex Number = new(
        @"(?:\d+|\b(?:one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|thirteen|fourteen|fifteen|sixteen|seventeen|eighteen|nineteen|twenty)\b|(?<![\w{])X(?![\w}]))(?![^\u0001\u0002]*\u0002)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>The row of a printed ability: the card's own names, numbers and mana costs replaced by <c>~</c>, <c>N</c> and <c>{M}</c>.</summary>
    public static string Normalise(string line, IEnumerable<string> ownNames)
    {
        var text = line.Replace('\t', ' ').Trim();
        foreach (var name in ownNames.Where(n => n.Length > 0).Distinct().OrderByDescending(n => n.Length).ThenBy(n => n, StringComparer.Ordinal))
            text = text.Replace(name, "~", StringComparison.Ordinal);
        text = Produced.Replace(text, m => m.Value.Replace('{', Open).Replace('}', Close));
        text = ManaRun.Replace(text, "{M}");
        text = Number.Replace(text, "N");
        return text.Replace(Open, '{').Replace(Close, '}');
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

    /// <summary>One row of a printed line, with the paragraph it comes from (its kind is read from that paragraph) and its section.</summary>
    public sealed record LineRow(string Text, string Paragraph, LineSection Section);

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
                if (rows.All(r => r.Text != text)) rows.Add(new LineRow(text, part.Text, part.Section));
            }
        return rows;
    }
}
