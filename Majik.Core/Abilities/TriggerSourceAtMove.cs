using Majik.Core.Cards;
using Majik.Core.Players;

namespace Majik.Core.Abilities;

/// <summary>The source object and controller of a look-back ability before the event (CR 603.10a, 603.3a).</summary>
internal readonly record struct TriggerSourceAtMove(ObjectRef? Object, Player? Controller, Layers.DurationHistory? History);

/// <summary>CR 603.3a, 603.4. What matched at trigger time, retained until publication.</summary>
internal readonly record struct TriggerMatch(ITriggeredAbility Ability, Events.GameEvent Event,
    TriggerFiring Values, TriggerSourceAtMove Source);
