using Majik.Core.Definitions;

namespace Majik.Core.CardText.Families;

/// <summary>"~ gains flying until end of turn", "Target creature gains first strike and trample until end of turn": a layer 6
/// effect for each keyword, in printed order, that ends in cleanup (CR 613.1f, 514.2).</summary>
public sealed class GrantEffectFamily : INodeFamily<EffectDef.GrantKeywords>
{
    private static readonly System.Text.RegularExpressions.Regex Printed = EffectPhrases.Compile(
        $@"^(?<s>[^.]+?) (?<v>gains?) (?<k>[^.]+?) (?<d>{EffectPhrases.DurationWords})$");

    public string Id => "effect.grant";

    public NodeKind Kind => NodeKind.Effect;

    public Type NodeType => typeof(EffectDef.GrantKeywords);

    public FamilyInfo Info { get; } = new()
    {
        Rules = ["CR 613.1f", "CR 702.1", "CR 514.2", "CR 611.2c"],
        Item = SliceInfo.Item,
        Form = ProofForm.Scenarios,
        Exclusions = [new ScenarioExclusion(Scenario.Replacement, "CR 613.1f, 614.1: a granted ability is a continuous effect (CR 611.1), not an event; no replacement effect modifies it")],
    };

    public EffectDef.GrantKeywords? Read(Phrase phrase, IGrammar grammar)
    {
        if (Printed.Match(phrase.Text) is not { Success: true } m) return null;
        if (EffectPhrases.Subject(grammar, phrase, m.Groups["s"].Value) is not { } who) return null;
        if (!EffectPhrases.Agrees(who, m.Groups["v"].Value, "gain")) return null;
        if (EffectPhrases.Keywords(grammar, phrase, m.Groups["k"].Value) is not { } keywords) return null;
        return EffectPhrases.Duration(grammar, phrase, m.Groups["d"].Value) is { } duration
            ? new EffectDef.GrantKeywords(who, keywords, duration)
            : null;
    }

    public string Render(EffectDef.GrantKeywords node, IRenderer renderer) =>
        $"{renderer.Render(NodeKind.Filter, node.Who)} {EffectPhrases.Verb(node.Who, "gain")} " +
        $"{EffectPhrases.KeywordList(renderer, node.Keywords)} {renderer.Render(NodeKind.Duration, node.Duration)}";
}
