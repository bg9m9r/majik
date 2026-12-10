using System.Text.RegularExpressions;
using Majik.Core.Definitions;

namespace Majik.Core.CardText.Families;

/// <summary>
/// The activated frame, "[cost], [cost]: [effect]." (CR 602.1): the costs are the comma-separated parts in printed order,
/// the effect one sentence. Each part is read by the grammar; the targets are those the sentence names, in the order
/// the grammar declared them (CR 602.2b). Any time its controller has priority (CR 602.5a); a restriction on when it may be
/// activated is a node of its own and a line that has one is not read.
/// </summary>
public sealed partial class ActivatedFrameFamily : INodeFamily<ActivatedAbilityDef>
{
    [GeneratedRegex(@"^(?<cost>[^:]+): (?<effect>[^:]+?)\.$")]
    private static partial Regex Printed();

    public string Id => "frame.activated";

    public NodeKind Kind => NodeKind.Ability;

    public Type NodeType => typeof(ActivatedAbilityDef);

    public FamilyInfo Info { get; } = new()
    {
        Rules = ["CR 602.1", "CR 602.2", "CR 602.5a", "CR 118.3"],
        Item = SliceInfo.Item,
        Form = ProofForm.PerCardGames,
    };

    public ActivatedAbilityDef? Read(Phrase phrase, IGrammar grammar)
    {
        if (Printed().Match(phrase.Text) is not { Success: true } m) return null;
        var costs = new List<CostDef>();
        foreach (var part in m.Groups["cost"].Value.Split(", "))
        {
            if (grammar.Read<CostDef>(NodeKind.Cost, phrase with { Text = part }) is not { } cost) return null;
            costs.Add(cost);
        }

        if (grammar.Read<EffectDef>(NodeKind.Effect, phrase with { Text = m.Groups["effect"].Value }) is not { } effect) return null;
        return new ActivatedAbilityDef(new Seq<CostDef>(costs), new Seq<Targeting.TargetSpec>(grammar.Targets), effect, TimingDef.AnyTime);
    }

    public string Render(ActivatedAbilityDef node, IRenderer renderer)
    {
        if (node.Timing != TimingDef.AnyTime) throw new InvalidOperationException("Only an ability at any time is read.");
        renderer.UseTargets([.. node.Targets]);
        var costs = string.Join(", ", node.Costs.Select(c => renderer.Render(NodeKind.Cost, c)));
        return $"{costs}: {SliceInfo.Sentence(renderer.Render(NodeKind.Effect, node.Effect))}.";
    }
}
