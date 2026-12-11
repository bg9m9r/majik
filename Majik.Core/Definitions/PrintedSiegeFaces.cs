using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.Parsing;
using Majik.Core.Cards.Types;
using Majik.Core.CardText;
using Majik.Core.Layers;

namespace Majik.Core.Definitions;

/// <summary>CR 310, 712. The printed faces and readable frames of a Siege.</summary>
internal static class PrintedSiegeFaces
{
    internal static bool CanBuild(CardDefinition print) =>
        print is { Layout: Layout.Transform, Faces.Count: 2 }
        && print.Faces[0].Printed.Types.Contains(CardType.Battle)
        && print.Faces[0].Printed.Subtypes.Contains(CardSubtype.Siege);

    internal static CardDefinition Read(CardDefinition print) =>
        new(print.Name, print.Layout, new Seq<FaceDef>(print.Faces.Select(ReadFace)), print.DefinitionKey);

    private static FaceDef ReadFace(FaceDef face)
    {
        var printed = new CardEntity { Name = face.Printed.Name, TypeLine = face.Printed.TypeLine ?? "" };
        var frames = face.Abilities.ToList();
        if (!face.Printed.Types.Contains(CardType.Sorcery))
        {
            foreach (var line in LineSplitter.Lines(face.Printed.OracleText, face: printed.Name))
            {
                if (line.IsModal || line.Section.Kind != SectionKind.None) continue;
                var paragraph = new FaceParagraph(line.Number, line.Text);
                if (frames.OfType<FrameDef>().Any(frame => frame.SourceParagraph == paragraph)) continue;
                foreach (var keyword in PrintedKeywordLines.Parse(line.Text))
                    if (KeywordMarkers.IsReadFromMarker(keyword.Name))
                        frames.Add(new PrintedTransformCreatureFaces.PrintedMarker(keyword) { SourceParagraph = paragraph });
                if (line.Text.Contains(':') && Grammar.Engine.ReadLine<ActivatedAbilityDef>(line.Text, printed, out _) is { } activation)
                    frames.Add(new PrintedTransformCreatureFaces.PrintedActivation(activation, line.Text) { SourceParagraph = paragraph });
            }
        }
        return new FaceDef(face.Printed, new Seq<AbilityDef>(frames), face.Spell);
    }
}
