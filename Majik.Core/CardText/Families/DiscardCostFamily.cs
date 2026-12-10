using Majik.Core.Definitions;

namespace Majik.Core.CardText.Families;

/// <summary>"Discard a card" as a cost: a card from your hand goes to your graveyard (CR 701.9a, 118.3).</summary>
public sealed class DiscardCostFamily : INodeFamily<CostDef.Discard>
{
    public string Id => "cost.discard";

    public NodeKind Kind => NodeKind.Cost;

    public Type NodeType => typeof(CostDef.Discard);

    public FamilyInfo Info { get; } = new()
    {
        Rules = ["CR 701.9a", "CR 118.3"],
        Item = SliceInfo.Item,
        Form = ProofForm.PerCardGames,
    };

    public CostDef.Discard? Read(Phrase phrase, IGrammar grammar) =>
        phrase.Text == "Discard a card" ? new CostDef.Discard(1) : null;

    public string Render(CostDef.Discard node, IRenderer renderer) =>
        node is { Count: 1, Filter: null } ? "Discard a card" : throw new InvalidOperationException("Only \"Discard a card\" is read.");
}
