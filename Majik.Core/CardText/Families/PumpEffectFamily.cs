using Majik.Core.Definitions;

namespace Majik.Core.CardText.Families;

/// <summary>"~ gets +1/+1 until end of turn", "Target creature gets -X/-X until end of turn", "Creatures you control get +1/+0
/// until end of turn": the affected creatures get the power and toughness the two numbers give, each fixed once as the
/// instruction resolves and ending in cleanup (CR 608.2h, 613.4c, 514.2).</summary>
public sealed class PumpEffectFamily : INodeFamily<EffectDef.ModifyPt>
{
    private static readonly System.Text.RegularExpressions.Regex Printed = EffectPhrases.Compile(
        $@"^(?<s>[^.]+?) (?<v>gets?) (?<p>{EffectPhrases.Pt})/(?<t>{EffectPhrases.Pt}) (?<d>{EffectPhrases.DurationWords})$");

    public string Id => "effect.pump";

    public NodeKind Kind => NodeKind.Effect;

    public Type NodeType => typeof(EffectDef.ModifyPt);

    public FamilyInfo Info { get; } = new()
    {
        Rules = ["CR 608.2h", "CR 613.4c", "CR 514.2", "CR 611.2c"],
        Item = SliceInfo.Item,
        Form = ProofForm.Scenarios,
        Exclusions = [new ScenarioExclusion(Scenario.Replacement, "CR 613.4c, 614.1: a power and toughness change is a continuous effect (CR 611.1), not an event; no replacement effect modifies it")],
    };

    public EffectDef.ModifyPt? Read(Phrase phrase, IGrammar grammar)
    {
        if (Printed.Match(phrase.Text) is not { Success: true } m) return null;
        if (EffectPhrases.Subject(grammar, phrase, m.Groups["s"].Value) is not { } who) return null;
        if (!EffectPhrases.Agrees(who, m.Groups["v"].Value, "get")) return null;
        return EffectPhrases.Duration(grammar, phrase, m.Groups["d"].Value) is { } duration
            ? EffectPhrases.Pump(grammar, phrase, who, m.Groups["p"].Value, m.Groups["t"].Value, duration)
            : null;
    }

    public string Render(EffectDef.ModifyPt node, IRenderer renderer) =>
        $"{renderer.Render(NodeKind.Filter, node.Who)} {EffectPhrases.Verb(node.Who, "get")} " +
        $"{EffectPhrases.Pair(renderer, node.Power, node.Toughness)} {renderer.Render(NodeKind.Duration, node.Duration)}";
}
