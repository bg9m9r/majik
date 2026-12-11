using Majik.Core.CardData;
using Majik.Core.CardData.Parsing;
using Majik.Core.CardText;
using Majik.Core.Cards.Types;
using Majik.Core.Layers;
using Majik.Core.Targeting;

namespace Majik.Core.Definitions;

/// <summary>
/// CR 714. Reads every Saga face of a printed card, whatever its layout, into the ordinary face
/// materializer: a <see cref="ChapterDef"/> for each chapter line, read ahead, and a Saga creature's
/// keywords. A chapter whose effect the grammar cannot read is still a chapter, with no effect. A line
/// that is none of these, and that no other reader took, refuses the build.
/// </summary>
internal static class PrintedSagaFaces
{
    private const string ReadAheadLine = "Read ahead";

    internal static bool CanRead(CardDefinition print) => print.Faces.Any(IsUnreadSaga);

    internal static CardDefinition Read(CardDefinition print) =>
        new(print.Name, print.Layout,
            new Seq<FaceDef>(print.Faces.Select(face => IsUnreadSaga(face) ? ReadFace(face) : face)),
            print.DefinitionKey)
        {
            Meld = print.Meld,
        };

    // A definition that carries its chapters already is not read again.
    private static bool IsUnreadSaga(FaceDef face) =>
        face.Printed.Subtypes.Contains(CardSubtype.Saga) && face.FinalChapter == 0
        && !string.IsNullOrWhiteSpace(face.Printed.OracleText);

    private static FaceDef ReadFace(FaceDef face)
    {
        var abilities = face.Abilities.ToList();
        var taken = abilities.OfType<FrameDef>().Select(frame => frame.SourceParagraph?.Number).ToHashSet();
        var row = new CardEntity { Name = face.Printed.Name, TypeLine = face.Printed.TypeLine ?? "" };
        foreach (var line in LineSplitter.Lines(face.Printed.OracleText, face: row.Name))
        {
            if (taken.Contains(line.Number)) continue;
            var paragraph = new FaceParagraph(line.Number, line.Text);
            abilities.AddRange(ReadLine(line, face, row).Select(frame => frame with { SourceParagraph = paragraph }));
        }
        return new FaceDef(face.Printed, new Seq<AbilityDef>(abilities), face.Spell);
    }

    private static IEnumerable<FrameDef> ReadLine(PrintedLine line, FaceDef face, CardEntity row)
    {
        if (line.Section.Kind == SectionKind.Chapter) return [ReadChapter(line, row)];
        if (line.Text.Equals(ReadAheadLine, StringComparison.OrdinalIgnoreCase)) return [new ReadAheadDef()];

        var keywords = PrintedKeywordLines.Parse(line.Text);
        var frames = keywords.Select(keyword => PrintedTransformCreatureFaces.ReadKeyword(keyword, face))
            .OfType<FrameDef>().ToList();
        if (keywords.Count == 0 || frames.Count != keywords.Count)
            throw new NotSupportedException($"{face.Printed.Name}: the line \"{line.Text}\" of a Saga is not read.");
        return frames;
    }

    private static ChapterDef ReadChapter(PrintedLine line, CardEntity row)
    {
        var chapters = ChapterDef.NumbersOf(line.Section.Label);
        var body = line.Text[(line.Text.IndexOf(" — ", StringComparison.Ordinal) + 3)..];
        if (!line.IsModal && body.EndsWith('.'))
        {
            var session = Grammar.Engine.Start(row);
            var phrase = new Phrase(SelfReference.Normalise(body[..^1], row), row);
            if (session.Read<EffectDef>(NodeKind.Effect, phrase) is { } effect)
                return new ChapterDef(chapters, line.Text, effect, new Seq<TargetSpec>(session.Targets));
        }
        return new ChapterDef(chapters, line.Text);
    }
}
