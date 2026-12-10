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
        Form = ProofForm.PerCardGames,
    };

    public CostDef.TapSelf? Read(Phrase phrase, IGrammar grammar) => phrase.Text == "{T}" ? new CostDef.TapSelf() : null;

    public string Render(CostDef.TapSelf node, IRenderer renderer) => "{T}";
}
