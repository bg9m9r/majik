using Majik.Core.Definitions;
using Majik.Core.Targeting;

namespace Majik.Core.CardText.Families;

/// <summary>The object chosen for a target of the ability: "target creature gets ..." (CR 115, 608.2b). The phrase is read
/// by <see cref="TargetPhraseFamily"/> and becomes a target of the ability being read; the node names its slot.</summary>
public sealed class AffectedTargetFamily : INodeFamily<Affected.Target>
{
    public string Id => "affected.target";

    public NodeKind Kind => NodeKind.Filter;

    public Type NodeType => typeof(Affected.Target);

    public FamilyInfo Info { get; } = new()
    {
        Rules = ["CR 115.1", "CR 608.2b", "CR 601.2c"],
        Item = SliceInfo.Item,
        Form = ProofForm.Scenarios,
        Exclusions = [new ScenarioExclusion(Scenario.Replacement, "CR 611.1, 614.1: what an effect affects is a description of objects, not an event; no replacement effect applies to it")],
    };

    public Affected.Target? Read(Phrase phrase, IGrammar grammar) =>
        grammar.Read<TargetSpec>(NodeKind.Filter, phrase) is { } spec ? new Affected.Target(grammar.DeclareTarget(spec)) : null;

    public string Render(Affected.Target node, IRenderer renderer) =>
        renderer.Render(NodeKind.Filter, renderer.Target(node.Slot));
}
