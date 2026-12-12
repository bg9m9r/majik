using Majik.Core.Events;

namespace Majik.Core.Abilities;

/// <summary>
/// Predicate that decides whether a game event causes a triggered ability to fire.
/// </summary>
public interface ITriggerCondition
{
    /// <summary>
    /// Concrete event type this condition cares about. Used by TriggerManager to
    /// subscribe selectively and short-circuit non-matching events.
    /// </summary>
    Type EventType { get; }

    /// <summary>
    /// True iff the event causes the ability to fire.
    /// </summary>
    bool Matches(GameEvent e, ITriggeredAbility ability);
}

/// <summary>An inherent rules trigger whose firing can be rebound to a game copy,
/// including while it is waiting for the stack.</summary>
internal interface ICopiableRulesTrigger : ITriggerCondition;

/// <summary>A trigger that records an actual firing. A legality query must leave
/// that record alone, and reversing the action must undo it (CR 732.1).</summary>
internal interface IRecordsTriggerFiring : ITriggerCondition
{
    void Queued(ITriggeredAbility firing);
    void Withdrawn(ITriggeredAbility firing);
}
