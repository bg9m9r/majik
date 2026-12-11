using System.Text.RegularExpressions;
using Majik.Core.CardData;
using Majik.Core.CardText;
using Majik.Core.Cards.Types;
using Majik.Core.Layers;
using Majik.Core.Targeting;

namespace Majik.Core.Definitions;

/// <summary>
/// CR 716, 719. Reads a Class or a Case face into the ordinary face materializer, by the sections
/// <see cref="LineSplitter"/> gives its lines: a <see cref="ClassLevelDef"/> for each level bar with the lines
/// under it, a <see cref="CaseToSolveDef"/>, a <see cref="CaseSolvedDef"/>, and the lines of the top section as
/// ordinary abilities (CR 716.3). An ability the grammar cannot read is an <see cref="UnreadSectionLineDef"/> in
/// its section, which refuses the card. A level bar whose cost is not read refuses the build.
/// </summary>
internal static partial class PrintedClassAndCaseFaces
{
    [GeneratedRegex(@"^When ~ becomes level (?<level>\d+), (?<effect>.+)\.$")]
    private static partial Regex BecomesLevel();

    internal static bool CanRead(CardDefinition print) => print.Faces.Any(IsUnread);

    internal static CardDefinition Read(CardDefinition print) =>
        new(print.Name, print.Layout,
            new Seq<FaceDef>(print.Faces.Select(face => IsUnread(face) ? ReadFace(face) : face)),
            print.DefinitionKey)
        {
            Meld = print.Meld,
        };

    // A definition that carries its sections already is not read again.
    private static bool IsUnread(FaceDef face) =>
        (face.Printed.Subtypes.Contains(CardSubtype.Class) || face.Printed.Subtypes.Contains(CardSubtype.Case))
        && !face.Abilities.Any(a => a is ClassLevelDef or CaseToSolveDef or CaseSolvedDef)
        && !string.IsNullOrWhiteSpace(face.Printed.OracleText);

    private static FaceDef ReadFace(FaceDef face)
    {
        var row = new CardEntity { Name = face.Printed.Name, TypeLine = face.Printed.TypeLine ?? "" };
        var lines = LineSplitter.Lines(face.Printed.OracleText,
            isClass: face.Printed.Subtypes.Contains(CardSubtype.Class), face: row.Name);
        var abilities = face.Abilities.ToList();
        // The level bar being read, and the abilities printed under it so far.
        (PrintedLine Line, int Level, CostDef.Mana Cost)? bar = null;
        var under = new List<FrameDef>();

        void CloseBar()
        {
            if (bar is not { } open) return;
            abilities.Add(new ClassLevelDef(open.Level, open.Cost, new Seq<FrameDef>(under))
            { SourceParagraph = Paragraph(open.Line) });
            under.Clear();
        }

        foreach (var line in lines)
        {
            if (LineSplitter.LevelBarCost(line.Text) is { } printedCost && line.Section.Kind == SectionKind.ClassLevel)
            {
                CloseBar();
                var cost = Grammar.Engine.Start().Read<CostDef.Mana>(NodeKind.Cost, new Phrase(printedCost))
                    ?? throw new NotSupportedException($"{row.Name}: the cost of the level bar \"{line.Text}\" is not read.");
                bar = (line, int.Parse(line.Section.Label, System.Globalization.CultureInfo.InvariantCulture), cost);
            }
            else if (line.Section.Kind == SectionKind.Case)
            {
                var body = line.Text[(line.Text.IndexOf(" — ", StringComparison.Ordinal) + 3)..];
                FrameDef section = line.Section.Label == "To solve"
                    ? new CaseToSolveDef(line.Text, ReadCondition(body, row))
                    : new CaseSolvedDef(Seq.Of(ReadAbility(line, body, row)));
                abilities.Add(section with { SourceParagraph = Paragraph(line) });
            }
            else if (bar is { } open) under.Add(ReadAbility(line, line.Text, row, open.Level));
            else abilities.Add(ReadAbility(line, line.Text, row));
        }
        CloseBar();
        return new FaceDef(face.Printed, new Seq<AbilityDef>(abilities), face.Spell);
    }

    private static FaceParagraph Paragraph(PrintedLine line) => new(line.Number, line.Text);

    /// <param name="line">The printed line.</param>
    /// <param name="text">The ability's own words: the line, without a "Solved —" before it.</param>
    /// <param name="row">The card, for the names it calls itself.</param>
    /// <param name="level">The level of the section it is under, if it is under a level bar.</param>
    private static FrameDef ReadAbility(PrintedLine line, string text, CardEntity row, int? level = null)
    {
        FrameDef? read = null;
        if (!line.IsModal)
        {
            if (level is { } n && BecomesLevel().Match(SelfReference.Normalise(text, row)) is { Success: true } m
                && m.Groups["level"].Value == n.ToString(System.Globalization.CultureInfo.InvariantCulture))
            {
                var effect = m.Groups["effect"].Value;
                var session = Grammar.Engine.Start(row);
                var phrase = new Phrase(char.ToUpperInvariant(effect[0]) + effect[1..], row);
                if (session.Read<EffectDef>(NodeKind.Effect, phrase) is { } node)
                    read = new BecomesClassLevelDef(n, text, node, new Seq<TargetSpec>(session.Targets));
            }
            else if (Grammar.Engine.ReadLine<ActivatedAbilityDef>(text, row, out _) is { } activation)
                read = new PrintedTransformCreatureFaces.PrintedActivation(activation, text);
        }
        return (read ?? new UnreadSectionLineDef(line.Text)) with { SourceParagraph = Paragraph(line) };
    }

    private static ConditionDef? ReadCondition(string body, CardEntity row) =>
        body.EndsWith('.')
            ? Grammar.Engine.Start(row).Read<ConditionDef.YouControlAtLeast>(NodeKind.Condition,
                new Phrase(SelfReference.Normalise(body[..^1], row), row))
            : null;
}
