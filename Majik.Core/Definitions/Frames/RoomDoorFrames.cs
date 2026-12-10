using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.Targeting;
using Majik.Core.Zones;

namespace Majik.Core.Definitions;

/// <summary>Rules 603.2, 709.5h. The triggered bounce on Bottomless Pool.</summary>
public sealed record UnlockBounceDef(int Door) : FrameDef
{
    internal override void Materialize(FrameBuildContext context)
    {
        var room = (Permanent)context.Card;
        var trigger = new TriggeredAbility(room, context.Owner,
            new EventTriggerCondition<RoomDoorUnlocked>((e, _) => e.Room == room && e.Ordinal == Door),
            effects: [new Effect("Return up to one target creature to its owner's hand", async rc =>
            {
                if (rc.ChosenTargets.FirstOrDefault()?.FirstOrDefault() is Permanent target)
                    await context.Build.Services.Zones.MoveCardToAsync(target, ZoneType.Hand, rc).ConfigureAwait(false);
            })],
            activeZones: [ZoneType.Battlefield],
            targetRequests: [TargetRequest.For(TargetSpec.Target("target creature", min: 0), BotIntent.Bounce)])
            { RoomDoorOrdinal = Door };
        context.Add(trigger);
    }
}

/// <summary>Rule 510.2. Draw once per damaged player, irrespective of the number of creatures.</summary>
public sealed record CombatHitDrawDef(int Door) : FrameDef
{
    internal override void Materialize(FrameBuildContext context)
    {
        var room = (Permanent)context.Card;
        context.Add(new TriggeredAbility(room, context.Owner,
            new EventTriggerCondition<CreaturesHitPlayer>((e, _) => e.Controller == room.Controller),
            effects: [Fx.ControllerDraws(room, 1, "Draw a card")], activeZones: [ZoneType.Battlefield])
            { RoomDoorOrdinal = Door });
    }
}
