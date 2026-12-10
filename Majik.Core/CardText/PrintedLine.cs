namespace Majik.Core.CardText;

/// <summary>What a card's layout makes of a line or a part of one: where it stands when that sets its meaning
/// (line-shape proof design, 2.1 "Section").</summary>
public enum SectionKind
{
    /// <summary>The line stands alone.</summary>
    None,
    /// <summary>A mode under a modal header (CR 700.2). The label is its position, from 1.</summary>
    Mode,
    /// <summary>A line inside a level band of a leveler (CR 711). The label is the band: "2-3", "4+".</summary>
    LevelBand,
    /// <summary>The level of a Class a line belongs to (CR 716), or the line that gets that level. The label is the level.</summary>
    ClassLevel,
    /// <summary>A Saga chapter ability (CR 714). The label is its chapter numbers: "I", "II, III".</summary>
    Chapter,
    /// <summary>"To solve" or "Solved" of a Case (CR 719).</summary>
    Case,
    /// <summary>A per-mode cost line, "+ {cost} — effect" (CR 702.172). The label is its cost.</summary>
    ModeCost,
}

/// <summary>A section: its <see cref="SectionKind"/> and the label that tells one of that kind from another.</summary>
public readonly record struct LineSection(SectionKind Kind, string Label = "")
{
    public static readonly LineSection None = new(SectionKind.None);

    public override string ToString() => Kind == SectionKind.None ? "-" : Label.Length == 0 ? Kind.ToString() : $"{Kind} {Label}";
}

/// <summary>One paragraph of a line: the whole of an ordinary line, the header or one mode of a modal one.</summary>
public sealed record LinePart(string Text, LineSection Section);

/// <summary>
/// One printed ability of a card (design 2.1): a paragraph of the rules text with reminder text removed
/// (CR 207.2), except that a modal paragraph, the header and its bullets, is one line (CR 700.2), because a mode is not
/// an ability. Line 0 is the card's characteristics. The one splitter (<see cref="PrintedLines"/>) makes them, and
/// the done records, the catalog and the three-seat table all number a card by them.
/// </summary>
/// <param name="Number">0 for the characteristics, then 1, 2, ... over the card's lines (the faces in order).</param>
/// <param name="Text">The line as printed, without a face's name; the parts of a modal line joined by a space.</param>
/// <param name="Section">Where the line stands; for a modal line, the header's.</param>
/// <param name="Parts">The paragraphs of the line: one, or the header and each mode.</param>
/// <param name="Face">The face the line is on, for a multi-faced card whose text is on its faces; null otherwise.</param>
public sealed record PrintedLine(int Number, string Text, LineSection Section, IReadOnlyList<LinePart> Parts, string? Face = null)
{
    /// <summary>A modal line: a header and its modes.</summary>
    public bool IsModal => Parts.Count > 1;

    /// <summary>The line as a done record and the three-seat table show it: with its face's name in front.</summary>
    public string RecordText => Face is null ? Text : $"{Face}: {Text}";
}
