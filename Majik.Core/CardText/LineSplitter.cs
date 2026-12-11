using System.Text.RegularExpressions;

namespace Majik.Core.CardText;

/// <summary>
/// The one splitter of printed text into lines (line-shape proof design, 6.3). A paragraph is a line (CR 113.2), with
/// reminder text removed (CR 207.2); the bullets of a modal paragraph belong to its header and make one line with it
/// (CR 700.2); a keyword list is one line however many keywords it lists (CR 702.1, #4917). Each line and each of its
/// parts is given its section (<see cref="SectionKind"/>).
/// </summary>
public static class LineSplitter
{
    private static readonly Regex Reminder = new(@"\([^()]*\)", RegexOptions.Compiled);
    private static readonly Regex Band = new(@"^LEVEL (?<band>\d+(?:-\d+|\+))$", RegexOptions.Compiled);
    private static readonly Regex ClassLevelUp = new(@"^(?<cost>.*): Level (?<level>\d+)$", RegexOptions.Compiled);
    private static readonly Regex ChapterMark = new(@"^(?<n>[IVX]+(?:, [IVX]+)*) — ", RegexOptions.Compiled);
    private static readonly Regex CaseMark = new(@"^(?<part>To solve|Solved) — ", RegexOptions.Compiled);
    private static readonly Regex ModeCostMark = new(@"^\+ (?<cost>(?:\{[^}]+\})+) — ", RegexOptions.Compiled);

    /// <summary>Whether a paragraph is a Saga chapter ability, "I — ..." or "II, III — ..." (CR 714.2).</summary>
    public static bool IsChapter(string paragraph) => ChapterMark.IsMatch(paragraph);

    /// <summary>The cost a class level bar prints, "{1}{R}" of "{1}{R}: Level 2" (CR 716.2); null for any other line.</summary>
    internal static string? LevelBarCost(string paragraph) =>
        ClassLevelUp.Match(paragraph) is { Success: true } bar ? bar.Groups["cost"].Value : null;

    internal static string WithoutReminderText(string paragraph) => Reminder.Replace(paragraph, "").Trim();

    /// <summary>The paragraphs of rules text, reminder text removed, empty ones dropped.</summary>
    public static IReadOnlyList<string> Paragraphs(string? oracle)
    {
        var paragraphs = new List<string>();
        if (string.IsNullOrWhiteSpace(oracle)) return paragraphs;
        // Taken from the whole text first: the card data breaks one reminder across two lines (Those Old Scientists).
        foreach (var raw in Reminder.Replace(oracle, "").Split('\n'))
        {
            var text = raw.Trim();
            if (text.Length > 0) paragraphs.Add(text);
        }
        return paragraphs;
    }

    /// <summary>The lines of one text, numbered from <paramref name="firstNumber"/>. <paramref name="isClass"/> is
    /// whether the card is a Class, whose level lines set the section of what follows (CR 716.2).</summary>
    public static IReadOnlyList<PrintedLine> Lines(string? oracle, bool isClass = false, string? face = null, int firstNumber = 1)
    {
        var groups = new List<List<string>>();
        foreach (var paragraph in Paragraphs(oracle))
        {
            // A bullet belongs to the paragraph before it, the header of the mode choice (CR 700.2).
            if (paragraph.StartsWith('•') && groups.Count > 0) groups[^1].Add(paragraph);
            else groups.Add([paragraph]);
        }

        var lines = new List<PrintedLine>(groups.Count);
        var band = "";
        var level = isClass ? "1" : "";
        foreach (var group in groups)
        {
            var header = group[0];
            if (Band.Match(header) is { Success: true } b) band = b.Groups["band"].Value;
            if (isClass && ClassLevelUp.Match(header) is { Success: true } up) level = up.Groups["level"].Value;
            var section = SectionOf(header, band, level);
            var parts = group.Count == 1
                ? [new LinePart(header, section)]
                : group.Select((text, i) => new LinePart(text, i == 0 ? section : new LineSection(SectionKind.Mode, i.ToString(System.Globalization.CultureInfo.InvariantCulture)))).ToList();
            lines.Add(new PrintedLine(firstNumber + lines.Count, string.Join(' ', group), section, parts, face));
        }
        return lines;
    }

    // What stands closest wins: a chapter, a case part and a per-mode cost are the line's own; then the level of a Class and
    // the band of a leveler, which hold every line until the next.
    private static LineSection SectionOf(string header, string band, string level)
    {
        if (ChapterMark.Match(header) is { Success: true } chapter) return new(SectionKind.Chapter, chapter.Groups["n"].Value);
        if (CaseMark.Match(header) is { Success: true } part) return new(SectionKind.Case, part.Groups["part"].Value);
        if (ModeCostMark.Match(header) is { Success: true } cost) return new(SectionKind.ModeCost, cost.Groups["cost"].Value);
        if (level.Length > 0) return new(SectionKind.ClassLevel, level);
        if (band.Length > 0) return new(SectionKind.LevelBand, band);
        return LineSection.None;
    }
}
