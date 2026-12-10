using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;

namespace Majik.Core.Abilities;

/// <summary>
/// CR 603.3b — a trigger condition that is another ability triggering
/// ("Whenever a permanent entering causes a triggered ability to trigger",
/// "Whenever the final chapter ability of a Saga you control triggers"). An
/// ability with such a condition is told of every other triggered ability as
/// it triggers (<see cref="TriggeredAbilityTriggeredEvent"/>), never of its
/// own triggering, and goes on the stack in the second part of the rule's
/// process, after every ability that triggered on anything else
/// (<see cref="Services.ApnapOrdering.Triggers"/>): it is above the ability
/// it triggered on and resolves first.
/// </summary>
public interface IAbilityTriggeredCondition : ITriggerCondition
{
}

/// <summary>
/// An <see cref="IAbilityTriggeredCondition"/> from a test of the ability that
/// triggered and the event that made it trigger.
/// </summary>
public sealed class AbilityTriggeredCondition : IAbilityTriggeredCondition
{
    private readonly Func<TriggeredAbilityTriggeredEvent, ITriggeredAbility, bool> _when;

    /// <param name="when">Whether the triggering of the event's ability makes
    /// the ability given second (the one with this condition) trigger.</param>
    public AbilityTriggeredCondition(Func<TriggeredAbilityTriggeredEvent, ITriggeredAbility, bool> when)
    {
        _when = when ?? throw new ArgumentNullException(nameof(when));
    }

    public Type EventType => typeof(TriggeredAbilityTriggeredEvent);

    public bool Matches(GameEvent e, ITriggeredAbility ability) =>
        e is TriggeredAbilityTriggeredEvent triggered && _when(triggered, ability);
}
