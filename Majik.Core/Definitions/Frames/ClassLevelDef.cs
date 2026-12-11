using Majik.Core.Abilities;
using Majik.Core.CardData.Classes;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Players.Agents;
using Majik.Core.Targeting;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Definitions;

/// <summary>
/// CR 716.2a. A class level bar, "[cost]: Level N", and the abilities printed under it: the activated ability
/// that makes the Class level N (<see cref="ClassLevelUp"/>), and the abilities it has while it is level N or
/// greater. The level itself is the permanent's (<see cref="ClassState"/>), never the definition's.
/// </summary>
public sealed record ClassLevelDef : FrameDef
{
    public ClassLevelDef(int level, CostDef.Mana cost, Seq<FrameDef> abilities)
    {
        if (level < 2) throw new ArgumentOutOfRangeException(nameof(level), "A level bar makes a Class level 2 or more.");
        ArgumentNullException.ThrowIfNull(cost);
        Level = level;
        Cost = cost;
        Abilities = abilities;
    }

    public int Level { get; }

    public CostDef.Mana Cost { get; }

    public Seq<FrameDef> Abilities { get; }

    internal override IEnumerable<LinkDef> Reads => Abilities.SelectMany(ability => ability.Reads);

    internal override void Materialize(FrameBuildContext context)
    {
        if (context.Card is not Permanent card)
            throw new NotSupportedException($"{context.Card.Name}: only a permanent has a level.");
        // A permanent that already has a level keeps it as it becomes a copy (CR 716.2b).
        var state = card.ClassState;
        if (state is null) card.AttachClassState(state = new ClassState(1));
        state.AddLevelBar(Level, ManaCost.Parse(Cost.Cost));
        context.Add(ClassLevelUp.Ability(card, context.Owner, state, Level, card.Name,
            publishOnResolve: true, label: $"{Cost.Cost}: Level {Level}"), SectionGate.Printed);
        context.AddSection(SectionGate.AtLevel(Level), Abilities);
    }
}

/// <summary>CR 716.2a, 603.2. "When this Class becomes level N, [effect]."</summary>
public sealed record BecomesClassLevelDef : FrameDef
{
    public BecomesClassLevelDef(int level, string text, EffectDef effect, Seq<TargetSpec> targets = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        ArgumentNullException.ThrowIfNull(effect);
        DefinitionTargets.RefuseRuntimeBound(targets);
        Level = level;
        Text = text;
        Effect = effect;
        Targets = targets;
    }

    public int Level { get; }

    public string Text { get; }

    public EffectDef Effect { get; }

    public Seq<TargetSpec> Targets { get; }

    internal override IEnumerable<LinkDef> Reads => Effect.Links;

    internal override void Materialize(FrameBuildContext context)
    {
        var card = (Permanent)context.Card;
        context.Add(new TriggeredAbility(card, context.Owner,
            new EventTriggerCondition<ClassLevelUpEvent>((e, ability) =>
                ReferenceEquals(e.Source, ability.Source) && e.ToLevel == Level),
            effects: [new Effect(Text, resolution => Effect.Resolve(new EffectContext(resolution, card)))],
            activeZones: [ZoneType.Battlefield],
            targetRequests: [.. Targets.Select(spec => TargetRequest.For(spec, Effect.Intent))]));
    }
}
