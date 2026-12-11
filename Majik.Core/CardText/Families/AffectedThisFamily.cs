using Majik.Core.Definitions;

namespace Majik.Core.CardText.Families;

/// <summary>The card itself as the object an effect acts on: "this creature" with the printed spelling of its self-reference, only
/// while it is the same object on the battlefield (CR 400.7, 611.2c).</summary>
public sealed class AffectedThisFamily : INodeFamily<Affected.ThisObject>
{
    public string Id => "affected.this";

    public NodeKind Kind => NodeKind.Filter;

    public Type NodeType => typeof(Affected.ThisObject);

    public FamilyInfo Info { get; } = new()
    {
        Rules = ["CR 400.7", "CR 611.2c", "CR 201.5"],
        Item = SliceInfo.Item,
        Form = ProofForm.Scenarios,
        Exclusions = [new ScenarioExclusion(Scenario.Replacement, "CR 611.1, 614.1: what an effect affects is a description of objects, not an event; no replacement effect applies to it")],
    };

    public Affected.ThisObject? Read(Phrase phrase, IGrammar grammar) =>
        SelfReference.IsWholeReference(phrase.Text, phrase.Card) ? new Affected.ThisObject(phrase.Text) : null;

    public string Render(Affected.ThisObject node, IRenderer renderer) => node.PrintedReference ?? SelfReference.Mark;
}
