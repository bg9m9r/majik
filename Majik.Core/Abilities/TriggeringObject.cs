using Majik.Core.Players;

namespace Majik.Core.Abilities;

/// <summary>The object a trigger event named: the card and the object of it that
/// was meant. Moved since, it is a new object (CR 400.7), and what was meant is
/// read from its last known information (CR 608.2h).</summary>
public sealed record TriggeringObject(Cards.Card Card, Cards.ObjectRef Object);

/// <summary>
/// CR 508.1b, 802.2a — the attack a trigger event named: what one creature was
/// declared attacking, and the defending player of that attack. A combat has no
/// defender of its own: with several players each attacking creature has its
/// own (CR 802.2a, 802.3).
/// </summary>
/// <param name="DefendingPlayer">The player attacked, or the controller of the
/// planeswalker attacked (CR 508.5).</param>
/// <param name="Attacked">The player or planeswalker the creature was declared
/// attacking.</param>
/// <param name="AttackedObject">The object of <paramref name="Attacked"/> that
/// was meant, when it is a permanent (CR 400.7).</param>
public sealed record TriggeringAttack(Player? DefendingPlayer, object Attacked, Cards.ObjectRef? AttackedObject)
{
    internal static TriggeringAttack Of(Domain.DomainEvents.CreatureAttacksEvent attack) => new(
        attack.DefendingPlayer, attack.DefendingPlayerOrPlaneswalker,
        (attack.DefendingPlayerOrPlaneswalker as Cards.Permanent)?.Ref);

    /// <summary>"The player or planeswalker it's attacking", while there is
    /// one: null once the planeswalker has left the battlefield, as the object
    /// that was attacked (CR 506.4c, 400.7).</summary>
    public object? Defender => Attacked is Cards.Permanent permanent
        ? permanent.Zone == Zones.ZoneType.Battlefield && permanent.Ref == AttackedObject ? permanent : null
        : Attacked;
}

/// <summary>
/// CR 603.2, 603.7c, 608.2h — what one firing of a triggered ability was told by
/// the event it triggered on: "that player", "it", "that much". The condition
/// stamps it as it matches, each firing keeps its own, and the effect reads it
/// off the <see cref="ResolutionContext"/>. A card never holds it in a variable
/// of its own: a second event before the first firing resolves would overwrite
/// it. Another thing an event names ("that spell", #5051) is a member here, a
/// setter on <see cref="TriggeredAbility"/> and a property of the context.
/// </summary>
internal readonly record struct TriggerFiring(
    Player? Player, TriggeringObject? Object, int? Amount, TriggeringAttack? Attack = null, Stack.IStackObject? TargetingEntry = null, int? CastX = null);
