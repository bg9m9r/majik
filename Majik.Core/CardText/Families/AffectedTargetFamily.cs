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

    public Affected.Target? Read(Phrase phrase, IGrammar grammar)
    {
        const string each = " each";
        const string and = " and ";
        var text = phrase.Text;
        var distributive = text.EndsWith(each, StringComparison.Ordinal);
        if (distributive) text = text[..^each.Length];

        Affected.ThisObject? source = null;
        var join = text.IndexOf(and, StringComparison.Ordinal);
        if (join >= 0 && distributive)
        {
            source = grammar.Read<Affected.ThisObject>(NodeKind.Filter, phrase with { Text = text[..join] });
            if (source is null) return null;
            text = text[(join + and.Length)..];
        }

        if (grammar.Read<TargetSpec>(NodeKind.Filter, phrase with { Text = text }) is not { } spec
            || distributive != (source is not null || spec.Max > 1)) return null;
        return new Affected.Target(grammar.DeclareTarget(spec), distributive, source);
    }

    public string Render(Affected.Target node, IRenderer renderer)
    {
        var target = renderer.Render(NodeKind.Filter, renderer.Target(node.Slot));
        var joined = node.JoinedSource is { } source
            ? renderer.Render(NodeKind.Filter, source) + " and " + target : target;
        return node.Distributive ? joined + " each" : joined;
    }
}
