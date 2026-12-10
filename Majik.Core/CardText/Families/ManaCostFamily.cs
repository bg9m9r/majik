using System.Text.RegularExpressions;
using Majik.Core.Definitions;

namespace Majik.Core.CardText.Families;

/// <summary>A mana cost, as the cost of an activated ability: "{2}{R}", "{X}", "{W/U}", "{0}" (CR 107.4, 118.1, 602.2b).
/// Snow ({S}) and Phyrexian mana are not read: the engine pays {S} as generic mana and a Phyrexian symbol takes a choice.</summary>
public sealed partial class ManaCostFamily : INodeFamily<CostDef.Mana>
{
    [GeneratedRegex(@"^(?:\{(?:\d+|[WUBRGCX]|[WUBRG]/[WUBRG]|2/[WUBRG])\})+$")]
    private static partial Regex Symbols();

    public string Id => "cost.mana";

    public NodeKind Kind => NodeKind.Cost;

    public Type NodeType => typeof(CostDef.Mana);

    public FamilyInfo Info { get; } = new()
    {
        Rules = ["CR 107.4", "CR 118.1", "CR 602.2b"],
        Item = SliceInfo.Item,
        Form = ProofForm.Scenarios,
        Exclusions = [new ScenarioExclusion(Scenario.Replacement, "CR 601.2h: a mana cost is paid by spending mana already in the pool, an action and no event a replacement effect modifies (CR 614.1); the production of mana is another event, and is the production family's")],
    };

    public CostDef.Mana? Read(Phrase phrase, IGrammar grammar) =>
        Symbols().IsMatch(phrase.Text) ? new CostDef.Mana(phrase.Text) : null;

    public string Render(CostDef.Mana node, IRenderer renderer) => node.Cost;
}
