using Majik.Core.Definitions;

namespace Majik.Core.CardText.Families;

/// <summary>"~ gets +2/+2 and gains trample until end of turn": the two instructions of one sentence about one subject for one
/// duration, in the order printed, each done in full before the next (CR 608.2c). It is a sequence of the nodes
/// of <see cref="PumpEffectFamily"/> and <see cref="GrantEffectFamily"/> with the subject and the duration shared, so a
/// target is read once (CR 115.3).</summary>
public sealed class PumpAndGrantEffectFamily : INodeFamily<EffectDef.Sequence>
{
    private static readonly System.Text.RegularExpressions.Regex Printed = EffectPhrases.Compile(
        $@"^(?<s>[^.]+?) (?<v>gets?) (?<p>{EffectPhrases.Pt})/(?<t>{EffectPhrases.Pt}) and (?<w>gains?) (?<k>[^.]+?) (?<d>{EffectPhrases.DurationWords})$");

    public string Id => "effect.pump-and-grant";

    public NodeKind Kind => NodeKind.Effect;

    public Type NodeType => typeof(EffectDef.Sequence);

    public FamilyInfo Info { get; } = new()
    {
        Rules = ["CR 608.2c", "CR 608.2h", "CR 613.4c", "CR 613.1f", "CR 514.2"],
        Item = SliceInfo.Item,
        Form = ProofForm.Scenarios,
        Exclusions = [new ScenarioExclusion(Scenario.Replacement, "CR 613.1f, 613.4c, 614.1: its two steps are continuous effects (CR 611.1), not events; no replacement effect modifies them")],
    };

    public EffectDef.Sequence? Read(Phrase phrase, IGrammar grammar)
    {
        if (Printed.Match(phrase.Text) is not { Success: true } m) return null;
        if (EffectPhrases.Subject(grammar, phrase, m.Groups["s"].Value) is not { } who) return null;
        if (!EffectPhrases.Agrees(who, m.Groups["v"].Value, "get") || !EffectPhrases.Agrees(who, m.Groups["w"].Value, "gain")) return null;
        if (EffectPhrases.Duration(grammar, phrase, m.Groups["d"].Value) is not { } duration) return null;
        if (EffectPhrases.Keywords(grammar, phrase, m.Groups["k"].Value) is not { } keywords) return null;
        return EffectPhrases.Pump(grammar, phrase, who, m.Groups["p"].Value, m.Groups["t"].Value, duration) is { } pump
            ? new EffectDef.Sequence(Seq.Of<EffectDef>(pump, new EffectDef.GrantKeywords(who, keywords, duration)))
            : null;
    }

    public string Render(EffectDef.Sequence node, IRenderer renderer)
    {
        if (node.Steps is not [EffectDef.ModifyPt pump, EffectDef.GrantKeywords grant] || pump.Who != grant.Who || pump.Duration != grant.Duration)
            throw new InvalidOperationException("Only a power and toughness change and a keyword grant with one subject and one duration is read.");
        return $"{renderer.Render(NodeKind.Filter, pump.Who)} {EffectPhrases.Verb(pump.Who, "get")} " +
               $"{EffectPhrases.Pair(renderer, pump.Power, pump.Toughness)} and {EffectPhrases.Verb(pump.Who, "gain")} " +
               $"{EffectPhrases.KeywordList(renderer, grant.Keywords)} {renderer.Render(NodeKind.Duration, pump.Duration)}";
    }
}
