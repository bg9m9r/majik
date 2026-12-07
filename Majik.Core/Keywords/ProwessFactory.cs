using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Spells;

namespace Majik.Core.Keywords;

/// <summary>
/// CR 702.108 — Prowess: "Whenever you cast a noncreature spell, this
/// creature gets +1/+1 until end of turn."
///
/// Built as a <see cref="TriggeredAbility"/> over <see cref="SpellCastEvent"/>;
/// effect registers a one-turn pump on the <see cref="ContinuousEffectsService"/>.
/// </summary>
public static class ProwessFactory
{
    public static TriggeredAbility Build(Creature source, ContinuousEffectsService effects)
    {
        if (source == null) throw new ArgumentNullException(nameof(source));
        if (effects == null) throw new ArgumentNullException(nameof(effects));

        var condition = new EventTriggerCondition<SpellCastEvent>((e, _) =>
            ReferenceEquals(e.Spell.Controller, source.Controller)
            && !CurrentTypes.HasType(e.Spell.Card, CardType.Creature));

        var pump = new Effect("prowess +1/+1 until end of turn", () =>
        {
            effects.Register(new ProwessPumpEffect(source));
        });

        var trigger = new TriggeredAbility(source, source.Controller!, condition, effects: new[] { pump }) { KeywordName = "Prowess" };
        BoundServices.AddOrUpdate(trigger, effects);
        return trigger;
    }

    /// <summary>The layers service each prowess trigger registers its pump on.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TriggeredAbility, ContinuousEffectsService> BoundServices = new();

    /// <summary>
    /// True when <paramref name="trigger"/> is a prowess trigger whose pump
    /// lands on <paramref name="effects"/>. A prowess trigger built on any
    /// other service (a throwaway one a factory made when it had no live
    /// service) pumps nothing the game reads (#3871).
    /// </summary>
    /// <summary>#4148 — a simulated copy's prowess trigger pumps on the copy's layers service.</summary>
    internal static void CarryOver(TriggeredAbility original, TriggeredAbility copy, Majik.Core.Simulation.SimRebinder rebinder)
    {
        if (BoundServices.TryGetValue(original, out var bound))
            BoundServices.AddOrUpdate(copy, (ContinuousEffectsService)rebinder.Rebind(bound)!);
    }

    public static bool PumpsOn(TriggeredAbility trigger, ContinuousEffectsService effects) =>
        BoundServices.TryGetValue(trigger, out var bound) && ReferenceEquals(bound, effects);

    private sealed class ProwessPumpEffect : ContinuousEffect
    {
        private readonly Permanent _target;
        public ProwessPumpEffect(Creature t) { _target = t; Tracks(_target); }
        public override Layer Layer => Layer.PT_Modify;
        public override bool ExpiresAtEndOfTurn => true;
        public override bool AppliesTo(Creature c) => ReferenceEquals(c, _target);
    // #4352 — the target may be a land animated into a creature (CR 613.1d).
    public override bool AppliesTo(Permanent permanent) => ReferenceEquals(permanent, _target);
        public override void Apply(CreatureCharacteristics chars)
        {
            chars.Power += 1;
            chars.Toughness += 1;
        }
    }
}
