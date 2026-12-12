using Majik.Core.Definitions;
using Majik.Core.Layers;

namespace Majik.Core.CardText.Families;

/// <summary>Reads a lasting condition on the source of a resolving ability (CR 611.2b).</summary>
public sealed class ConditionalDurationFamily : INodeFamily<DurationDef.Conditional>
{
    private const string Prefix = "for as long as ";
    private const string Tapped = " remains tapped";
    private const string Present = " remains on the battlefield";

    public string Id => "duration.conditional";

    public NodeKind Kind => NodeKind.Duration;

    public Type NodeType => typeof(DurationDef.Conditional);

    public FamilyInfo Info { get; } = new()
    {
        Rules = ["CR 611.2b", "CR 400.7"],
        Item = "Majik-Gaming/majik#5453",
        Form = ProofForm.Scenarios,
    };

    public DurationDef.Conditional? Read(Phrase phrase, IGrammar grammar)
    {
        if (!phrase.Text.StartsWith(Prefix, StringComparison.Ordinal)) return null;
        var body = phrase.Text[Prefix.Length..];
        if (body.StartsWith("you control ", StringComparison.Ordinal))
        {
            var terms = body["you control ".Length..].Split(" and ", StringSplitOptions.None);
            if (!IsSource(terms[0], phrase) || terms.Length > 2) return null;
            var control = new DurationCondition(DurationObject.Source, DurationState.ControlledByYou);
            if (terms.Length == 1) return new(Seq.Of(control), terms[0]);
            return terms[1] == terms[0] + Tapped
                ? new(Seq.Of(control, new DurationCondition(DurationObject.Source, DurationState.Tapped)), terms[0])
                : null;
        }

        var suffix = body.EndsWith(Tapped, StringComparison.Ordinal) ? Tapped
            : body.EndsWith(Present, StringComparison.Ordinal) ? Present : null;
        if (suffix is null) return null;
        var source = body[..^suffix.Length];
        return IsSource(source, phrase)
            ? new(Seq.Of(new DurationCondition(DurationObject.Source, suffix == Tapped
                ? DurationState.Tapped : DurationState.OnBattlefield)), source)
            : null;
    }

    private static bool IsSource(string text, Phrase phrase) => SelfReference.IsWholeReference(text, phrase.Card);

    public string Render(DurationDef.Conditional node, IRenderer renderer)
    {
        var source = node.SourceWords ?? "~";
        if (node.Conditions.Any(t => t.Object != DurationObject.Source))
            throw new InvalidOperationException("This family renders conditions on the source.");
        return Prefix + (node.Conditions switch
        {
            [{ State: DurationState.Tapped }] => source + Tapped,
            [{ State: DurationState.OnBattlefield }] => source + Present,
            [{ State: DurationState.ControlledByYou }] => "you control " + source,
            [{ State: DurationState.ControlledByYou }, { State: DurationState.Tapped }] =>
                "you control " + source + " and " + source + Tapped,
            _ => throw new InvalidOperationException("This family does not render that combination of duration terms."),
        });
    }
}
