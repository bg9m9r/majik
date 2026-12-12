using Majik.Core.Abilities;
using Majik.Core.Players.Agents;
using Majik.Core.Targeting;

namespace Majik.Core.Definitions;

/// <summary>
/// CR 602 — "[cost]: [effect]". The costs are the comma-separated parts in printed order,
/// the targets are chosen as the ability is put on the stack (CR 602.2b) and the effect is
/// done as it resolves. The runtime <see cref="ActivatedAbility"/> it makes holds this
/// record and its card, is <see cref="ActivatedAbility.RebindSafe"/> and so goes through
/// the existing re-sourcing (CR 707.2); the game clone remaps its card like any other.
/// A mana ability (CR 605.1a) is such an ability that meets the rule, a computed property;
/// a loyalty ability (CR 606) is one with a loyalty cost leaf.
/// </summary>
public sealed record ActivatedAbilityDef : FrameDef
{
    public ActivatedAbilityDef(Seq<CostDef> costs, Seq<TargetSpec> targets, EffectDef effect, TimingDef timing, string? flavorWord = null)
    {
        if (flavorWord is { Length: 0 }) throw new ArgumentException("A flavor word is a word.", nameof(flavorWord));
        ArgumentNullException.ThrowIfNull(effect);
        ArgumentNullException.ThrowIfNull(timing);
        DefinitionTargets.RefuseRuntimeBound(targets);
        Costs = costs;
        Targets = targets;
        Effect = effect;
        Timing = timing;
        FlavorWord = flavorWord;
    }

    public Seq<CostDef> Costs { get; }

    public Seq<TargetSpec> Targets { get; }

    public EffectDef Effect { get; }

    public TimingDef Timing { get; }

    /// <summary>The word the printed ability starts with ("Leap of Faith — {3}: ..."). It has no rules meaning (CR 207.2c): the ability
    /// does what its costs and effect say, and a word that stands for a rule is no flavor word.</summary>
    public string? FlavorWord { get; }

    /// <summary>CR 702.142. This activated ability is a boast ability.</summary>
    public bool Boast { get; init; }

    /// <summary>The reader's activated form of a CR 702.178 conditional grant.</summary>
    public bool MaxSpeed { get; init; }

    /// <summary>CR 113.6b. The zone specified by the ability, if its costs do not specify it.</summary>
    public Zones.ZoneType? ActivatedFrom { get; init; }

    internal override IEnumerable<LinkDef> Reads => Effect.Links;

    internal override void Materialize(FrameBuildContext context) => Materialize(context, printedLine: null);

    internal void Materialize(FrameBuildContext context, string? printedLine) =>
        context.Add(Bind(context.Card, context.Owner, printedLine), atMaxSpeed: MaxSpeed);

    internal ActivatedAbility Bind(Cards.ICard card, Players.Player owner, string? printedLine = null)
    {
        if (MaxSpeed) printedLine = Keywords.SpeedRules.GrantedText(printedLine) ?? printedLine;
        var cost = new CostContext(card, owner);
        var effect = Effect;
        var ability = new ActivatedAbility(
            source: card,
            controller: owner,
            costs: Costs.Select(part => part.Bind(cost)).ToList(),
            effects: [new BoundEffect(effect, card, printedLine ?? $"{card.Name}: ability")],
            targetRequests: Targets.Select(spec => TargetRequest.For(spec, effect.Intent)).ToList(),
            sorcerySpeed: Timing.SorcerySpeed,
            rebindSafe: true)
        {
            Definition = this,
            ActivatedFrom = ActivatedFrom,
            Label = printedLine ?? FlavorWord,
            KeywordName = Boast ? Keywords.BoastAbility.Keyword : null,
        };
        return ability;
    }

    internal sealed class BoundEffect(EffectDef node, Cards.ICard card, string description) : IEffect
    {
        internal EffectDef Node { get; } = node;
        public string Description { get; } = description;
        public ValueTask ExecuteAsync(ResolutionContext resolution) => Node.Resolve(new EffectContext(resolution, card));
    }
}
