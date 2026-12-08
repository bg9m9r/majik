using Majik.Core.Combat;
using Majik.Core.Events;

namespace Majik.Core.Domain.DomainEvents;

/// <summary>
/// CR 508.1 — attackers were declared: one event for the whole declaration,
/// after each attacker's <see cref="CreatureAttacksEvent"/>. It is what
/// "whenever you attack" and "whenever you attack with ..." trigger on
/// (CR 508.1m, 508.3). A combat in which no creature was declared has none
/// (CR 508.8), and a creature put onto the battlefield attacking raises none
/// (CR 508.4).
/// </summary>
public class AttackersDeclaredEvent : GameEvent
{
    /// <summary>The game's combat (<c>Game.Combat</c>), as it goes on: read at
    /// resolution it answers for then, not for the declaration.</summary>
    public CombatState Combat { get; }

    public AttackersDeclaredEvent(CombatState combat)
        : base()
    {
        Combat = combat ?? throw new ArgumentNullException(nameof(combat));
    }
}
