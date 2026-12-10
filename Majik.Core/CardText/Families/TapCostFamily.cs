using Majik.Core.Definitions;

namespace Majik.Core.CardText.Families;

/// <summary>"{T}" as a cost: tap the source (CR 602.5a, 302.6).</summary>
public sealed class TapCostFamily : INodeFamily<CostDef.TapSelf>
{
    public string Id => "cost.tap";

    public NodeKind Kind => NodeKind.Cost;

    public Type NodeType => typeof(CostDef.TapSelf);

    public FamilyInfo Info { get; } = new()
    {
        Rules = ["CR 602.5a", "CR 302.6", "CR 107.5"],
        Item = SliceInfo.Item,
        Form = ProofForm.Scenarios,
        Exclusions = [new ScenarioExclusion(Scenario.Replacement, "CR 602.2b, 614.1: tapping the source is a cost paid as the ability is activated; it is an action of the player and no replacement effect modifies it")],
    };

    public CostDef.TapSelf? Read(Phrase phrase, IGrammar grammar) => phrase.Text == "{T}" ? new CostDef.TapSelf() : null;

    public string Render(CostDef.TapSelf node, IRenderer renderer) => "{T}";
}
