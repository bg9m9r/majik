using Majik.Core.Events;

namespace Majik.Core.Abilities;

/// <summary>
/// Trigger condition that fires when an event of type <typeparamref name="TEvent"/>
/// is published and a caller-supplied predicate returns true.
/// </summary>
public sealed class EventTriggerCondition<TEvent> : ITriggerCondition
    where TEvent : GameEvent
{
    private readonly Func<TEvent, ITriggeredAbility, bool> _predicate;
    private readonly ZoneTriggerTiming _timing;
    private readonly Func<TEvent, ZoneTriggerTiming>? _timingFor;

    public Type EventType => typeof(TEvent);
    ZoneTriggerTiming ITriggerCondition.ZoneTiming => _timing;
    ZoneTriggerTiming ITriggerCondition.TimingFor(GameEvent e) =>
        _timingFor is not null && e is TEvent typed ? _timingFor(typed) : _timing;

    public EventTriggerCondition(Func<TEvent, ITriggeredAbility, bool> predicate)
        : this(predicate, ITriggerCondition.DefaultTiming(typeof(TEvent)))
    {
    }

    internal EventTriggerCondition(Func<TEvent, ITriggeredAbility, bool> predicate,
        ZoneTriggerTiming timing, Func<TEvent, ZoneTriggerTiming>? timingFor = null)
    {
        _predicate = predicate ?? throw new ArgumentNullException(nameof(predicate));
        _timing = timing;
        _timingFor = timingFor;
    }

    public bool Matches(GameEvent e, ITriggeredAbility ability)
    {
        if (e is not TEvent typed)
        {
            return false;
        }

        return _predicate(typed, ability);
    }
}
