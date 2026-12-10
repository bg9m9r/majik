using Majik.Core.Abilities;
using Majik.Core.StateMachine;
using Majik.Core.Zones;

namespace Majik.Core.Definitions;

/// <summary>Rules 503.1a, 603.2. At the beginning of the specified step of your turn.</summary>
public sealed record ControllerStepDef(StepStateType Step, EffectDef Effect) : FrameDef
{
    internal override IEnumerable<LinkDef> Reads => Effect.Links;

    internal override void Materialize(FrameBuildContext context)
    {
        var card = context.Card;
        context.Add(new TriggeredAbility(card, context.Owner, Triggers.OnStepBegin(context.Owner, Step),
            effects: [new Effect($"{card.Name}: beginning of your {Step}",
                resolution => Effect.Resolve(new EffectContext(resolution, card)))],
            activeZones: [ZoneType.Battlefield]));
    }
}
