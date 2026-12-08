using Majik.Core.Combat;
using Majik.Core.Events;

namespace Majik.Core.Domain.DomainEvents;

/// <summary>
/// CR 511.3 — a combat in which a creature attacked is over: published as the
/// end of combat step ends, just before every creature is removed from combat.
/// </summary>
public class CombatEndedEvent : GameEvent
{
    /// <summary>The combat that is ending, still as it was.</summary>
    public CombatState Combat { get; }

    public CombatEndedEvent(CombatState combat)
        : base()
    {
        Combat = combat ?? throw new ArgumentNullException(nameof(combat));
    }
}
