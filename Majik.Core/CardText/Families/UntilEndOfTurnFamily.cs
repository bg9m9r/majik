using Majik.Core.Layers;

namespace Majik.Core.CardText.Families;

/// <summary>"until end of turn": the effect ends in the cleanup step (CR 514.2, 611.2a).</summary>
public sealed class UntilEndOfTurnFamily : INodeFamily<DurationDef>
{
    public const string Words = "until end of turn";

    public string Id => "duration.until-end-of-turn";

    public NodeKind Kind => NodeKind.Duration;

    public Type NodeType => typeof(DurationDef);

    public FamilyInfo Info { get; } = new()
    {
        Rules = ["CR 514.2", "CR 611.2a"],
        Item = SliceInfo.Item,
        Form = ProofForm.Scenarios,
        Exclusions = [new ScenarioExclusion(Scenario.Replacement, "CR 514.2, 614.1: the end of an effect at cleanup is no event a replacement effect modifies")],
    };

    public DurationDef? Read(Phrase phrase, IGrammar grammar) => phrase.Text == Words ? DurationDef.UntilEndOfTurn : null;

    public string Render(DurationDef node, IRenderer renderer) =>
        node.Equals(DurationDef.UntilEndOfTurn) ? Words : throw new InvalidOperationException($"{node} is not a duration this family prints.");
}
