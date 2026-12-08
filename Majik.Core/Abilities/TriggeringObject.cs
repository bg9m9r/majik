using Majik.Core.Players;

namespace Majik.Core.Abilities;

/// <summary>The object a trigger event named: the card and the object of it that
/// was meant. Moved since, it is a new object (CR 400.7), and what was meant is
/// read from its last known information (CR 608.2h).</summary>
public sealed record TriggeringObject(Cards.Card Card, Cards.ObjectRef Object);

/// <summary>
/// CR 603.2, 603.7c, 608.2h — what one firing of a triggered ability was told by
/// the event it triggered on: "that player", "it", "that much". The condition
/// stamps it as it matches, each firing keeps its own, and the effect reads it
/// off the <see cref="ResolutionContext"/>. A card never holds it in a variable
/// of its own: a second event before the first firing resolves would overwrite
/// it. Another thing an event names ("that spell", #5051) is a member here, a
/// setter on <see cref="TriggeredAbility"/> and a property of the context.
/// </summary>
internal readonly record struct TriggerFiring(Player? Player, TriggeringObject? Object, int? Amount);
