using System.Collections.Frozen;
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
    [GeneratedRegex(@"^(?:(?<word>[A-Z][A-Za-z' ]+?) — )?(?<cost>[^:—]+): (?<effect>[^:]+?)\.$")]
    private static partial Regex Printed();

    /// <summary>The words before a dash that stand for a rule (CR 207.2c, 702): the ability that follows is restricted by it, or is
    /// not activated from the battlefield. A line that starts with one is not read.</summary>
    private static readonly System.Collections.Frozen.FrozenSet<string> RulesWords = new[]
    {
        "Boast", "Max speed", "Exhaust", "Forecast", "Cohort", "Channel", "Cycling", "Level up", "Equip", "Crew", "Saddle", "Ninjutsu",
        "Unearth", "Embalm", "Eternalize", "Scavenge", "Transmute", "Reinforce", "Bloodrush", "Landcycling", "Typecycling", "Suspend",
    }.ToFrozenSet(StringComparer.Ordinal);

    public string Id => "frame.activated";

    public NodeKind Kind => NodeKind.Ability;

    public Type NodeType => typeof(ActivatedAbilityDef);

    public FamilyInfo Info { get; } = new()
    {
        Rules = ["CR 602.1", "CR 602.2", "CR 602.5a", "CR 118.3"],
        Item = SliceInfo.Item,
        Form = ProofForm.Scenarios,
        OldRouteDisagreements =
        [
            "Arcbound Whelp",
            "Artificer's Dragon",
            "Bulwark Ox",
            "Cromat",
            "Dracoplasm",
            "Dragon Whisperer",
            "Ghost-Lit Nourisher",
            "Hackrobat",
            "Invasion of Gobakhan // Lightshield Array",
            "Kavu Glider",
            "Kessig Wolf Run",
            "Knight of Stromgald",
            "Morphling",
            "Order of Leitbur",
            "Order of the Ebon Hand",
            "Order of the White Shield",
            "Rakdos Pit Dragon",
            "Savage Knuckleblade",
            "Skyship Stalker",
            "Stillmoon Cavalier",
            "Stromgald Crusader",
            "Thornling",
            "Truefire Paladin",
            "Vibranium Mining Mech",
            "White Shield Crusader",
            "Windreaver",
        ],
    };

    public ActivatedAbilityDef? Read(Phrase phrase, IGrammar grammar)
    {
        if (Printed().Match(phrase.Text) is not { Success: true } m) return null;
        var word = m.Groups["word"].Success ? m.Groups["word"].Value : null;
        if (word is not null && RulesWords.Contains(word)) return null;
        var costs = new List<CostDef>();
        foreach (var part in m.Groups["cost"].Value.Split(", "))
        {
            if (grammar.Read<CostDef>(NodeKind.Cost, phrase with { Text = part }) is not { } cost) return null;
            costs.Add(cost);
        }

        if (grammar.Read<EffectDef>(NodeKind.Effect, phrase with { Text = m.Groups["effect"].Value }) is not { } effect) return null;
        return new ActivatedAbilityDef(new Seq<CostDef>(costs), new Seq<Targeting.TargetSpec>(grammar.Targets), effect, TimingDef.AnyTime, word);
    }

    public string Render(ActivatedAbilityDef node, IRenderer renderer)
    {
        if (node.Timing != TimingDef.AnyTime) throw new InvalidOperationException("Only an ability at any time is read.");
        renderer.UseTargets([.. node.Targets]);
        var costs = string.Join(", ", node.Costs.Select(c => renderer.Render(NodeKind.Cost, c)));
        return $"{(node.FlavorWord is null ? "" : node.FlavorWord + " — ")}{costs}: {SliceInfo.Sentence(renderer.Render(NodeKind.Effect, node.Effect))}.";
    }
}
