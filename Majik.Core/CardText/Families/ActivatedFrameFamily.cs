using System.Collections.Frozen;
using System.Text.RegularExpressions;
using Majik.Core.Abilities;
using Majik.Core.Definitions;

namespace Majik.Core.CardText.Families;

/// <summary>
/// The activated frame, "[cost], [cost]: [effect]." (CR 602.1): the costs are the comma-separated parts in printed order,
/// the effect one sentence. Each part is read by the grammar; the targets are those the sentence names, in the order
/// the grammar declared them (CR 602.2b). The frame reads the Boast and Max speed prefixes. Other timing or zone
/// clauses need their own reading.
/// </summary>
public sealed partial class ActivatedFrameFamily : INodeFamily<ActivatedAbilityDef>
{
    [GeneratedRegex(@"^(?:(?<word>[A-Z][A-Za-z' ]+?) — )?(?<cost>[^:—]+): (?<effect>[^:]+?)\.$")]
    private static partial Regex Printed();

    /// <summary>Ability words (CR 207.2c) and the keywords newer than the engine's list: with the keywords of CR 702
    /// (<see cref="KeywordNames"/>), the words before a dash that a rule or a printed condition goes with.</summary>
    private static readonly FrozenSet<string> AbilityWords = new[]
    {
        "Adamant", "Bloodrush", "Channel", "Cohort", "Corrupted", "Coven", "Delirium", "Domain", "Federation", "Ferocious", "Formidable",
        "Grandeur", "Hellbent", "Imprint", "Landfall", "Magecraft", "Metalcraft", "Morbid", "Paradox", "Parley", "Power-up", "Radiance",
        "Raid", "Renew", "Strange new worlds", "Threshold",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>The word before a dash is more than flavor: the ability that follows is restricted by it or is not activated from the
    /// battlefield, and the line is not read. Any other is a flavor word, which has no rules meaning (CR 207.2d).</summary>
    internal static bool IsRulesWord(string word) => KeywordNames.TryCanonical(word, out _) || AbilityWords.Contains(word);

    public string Id => "frame.activated";

    public NodeKind Kind => NodeKind.Ability;

    public Type NodeType => typeof(ActivatedAbilityDef);

    public FamilyInfo Info { get; } = new()
    {
        Rules = ["CR 602.1", "CR 602.2", "CR 602.5a", "CR 118.3"],
        Item = SliceInfo.Item,
        Form = ProofForm.Scenarios,
    };

    public ActivatedAbilityDef? Read(Phrase phrase, IGrammar grammar)
    {
        if (Printed().Match(phrase.Text) is not { Success: true } m) return null;
        var word = m.Groups["word"].Success ? m.Groups["word"].Value : null;
        var boast = word == Keywords.BoastAbility.Keyword;
        var maxSpeed = word == Keywords.SpeedRules.MaxSpeed;
        if (!boast && !maxSpeed && word is not null && IsRulesWord(word)) return null;
        var costs = new List<CostDef>();
        foreach (var part in m.Groups["cost"].Value.Split(", "))
        {
            if (grammar.Read<CostDef>(NodeKind.Cost, phrase with { Text = part }) is not { } cost) return null;
            costs.Add(cost);
        }

        if (grammar.Read<EffectDef>(NodeKind.Effect, phrase with { Text = m.Groups["effect"].Value }) is not { } effect) return null;
        return new ActivatedAbilityDef(new Seq<CostDef>(costs), new Seq<Targeting.TargetSpec>(grammar.Targets), effect,
            TimingDef.AnyTime, boast || maxSpeed ? null : word) { Boast = boast, MaxSpeed = maxSpeed };
    }

    public string Render(ActivatedAbilityDef node, IRenderer renderer)
    {
        if (node.Timing != TimingDef.AnyTime || node.ActivatedFrom is not null)
            throw new InvalidOperationException("The frame does not read explicit timing or zone clauses.");
        renderer.UseTargets([.. node.Targets]);
        var costs = string.Join(", ", node.Costs.Select(c => renderer.Render(NodeKind.Cost, c)));
        var word = node.Boast ? Keywords.BoastAbility.Keyword : node.MaxSpeed ? Keywords.SpeedRules.MaxSpeed : node.FlavorWord;
        return $"{(word is null ? "" : word + " — ")}{costs}: {SliceInfo.Sentence(renderer.Render(NodeKind.Effect, node.Effect))}.";
    }
}
