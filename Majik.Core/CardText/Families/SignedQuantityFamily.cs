using System.Text.RegularExpressions;
using Majik.Core.Definitions;

namespace Majik.Core.CardText.Families;

/// <summary>
/// A signed number of a power or toughness change: "+2", "-1", "+0", "-0", "+X", "-X" (CR 107.3, 107.1, 608.2h). X is its
/// own reading and is not a number. "-0" is the negation of zero, so the sign printed is the sign read back: a
/// fixed number carries no sign of its own at zero.
/// </summary>
public sealed partial class SignedQuantityFamily : INodeFamily<QuantityDef>
{
    [GeneratedRegex(@"^(?<sign>[+-])(?<n>\d+|X)$")]
    private static partial Regex Printed();

    public string Id => "quantity.signed";

    public NodeKind Kind => NodeKind.Quantity;

    public Type NodeType => typeof(QuantityDef);

    public FamilyInfo Info { get; } = new()
    {
        Rules = ["CR 107.1", "CR 107.3", "CR 608.2h", "CR 613.4c"],
        Item = SliceInfo.Item,
        Form = ProofForm.Scenarios,
        Exclusions = [new ScenarioExclusion(Scenario.Replacement, "CR 107.1, 614.1: a number is no event; no replacement effect applies to it")],
    };

    public QuantityDef? Read(Phrase phrase, IGrammar grammar)
    {
        if (Printed().Match(phrase.Text) is not { Success: true } m) return null;
        var minus = m.Groups["sign"].Value == "-";
        var n = m.Groups["n"].Value;
        if (n == "X") return minus ? new QuantityDef.Negated(QuantityDef.AnnouncedX) : QuantityDef.AnnouncedX;
        if (!int.TryParse(n, out var value) || n.Length > 1 && n[0] == '0') return null;
        if (!minus) return QuantityDef.Of(value);
        return value == 0 ? new QuantityDef.Negated(QuantityDef.Of(0)) : QuantityDef.Of(-value);
    }

    public string Render(QuantityDef node, IRenderer renderer)
    {
        if (node is QuantityDef.Fixed { Value: >= 0 } plus) return $"+{plus.Value}";
        if (node is QuantityDef.Fixed minus) return minus.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (node is QuantityDef.X) return "+X";
        if (node is QuantityDef.Negated { Inner: QuantityDef.X }) return "-X";
        if (node is QuantityDef.Negated { Inner: QuantityDef.Fixed { Value: 0 } }) return "-0";
        throw new InvalidOperationException($"{node} is not a number this family prints.");
    }
}
