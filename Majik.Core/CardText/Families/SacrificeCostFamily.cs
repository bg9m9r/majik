using System.Text.RegularExpressions;
using Majik.Core.Definitions;
using Majik.Core.Targeting;

namespace Majik.Core.CardText.Families;

/// <summary>"Sacrifice a creature", "Sacrifice another artifact": sacrifice one permanent you control that the noun phrase
/// picks (CR 701.21a). The phrase is read by the filter family; the cost keeps it as printed.</summary>
public sealed partial class SacrificeCostFamily : INodeFamily<CostDef.Sacrifice>
{
    [GeneratedRegex(@"^Sacrifice (?<noun>(?:an?|another) .+)$")]
    private static partial Regex Printed();

    public string Id => "cost.sacrifice";

    public NodeKind Kind => NodeKind.Cost;

    public Type NodeType => typeof(CostDef.Sacrifice);

    public FamilyInfo Info { get; } = new()
    {
        Rules = ["CR 701.21a", "CR 118.3", "CR 109.4"],
        Item = SliceInfo.Item,
        Form = ProofForm.PerCardGames,
    };

    public CostDef.Sacrifice? Read(Phrase phrase, IGrammar grammar)
    {
        if (Printed().Match(phrase.Text) is not { Success: true } m) return null;
        var noun = m.Groups["noun"].Value;
        return grammar.Read<ObjectFilter>(NodeKind.Filter, phrase with { Text = noun }) is { } filter
            ? new CostDef.Sacrifice(filter, 1, noun)
            : null;
    }

    public string Render(CostDef.Sacrifice node, IRenderer renderer) =>
        $"Sacrifice {renderer.Render(NodeKind.Filter, node.Filter)}";
}
