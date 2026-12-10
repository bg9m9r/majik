using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Services;
using Majik.Core.Zones;

namespace Majik.Core.Keywords;

/// <summary>
/// CR 701.46 — adapt N, the one entry point of the action.
/// <para>
/// CR 701.46a — "Adapt N" means "If this permanent has no +1/+1 counters on
/// it, put N +1/+1 counters on it." The condition is read as the instruction
/// is followed (CR 608.2c), not as the ability is activated: a permanent that
/// got a counter in between gets none, and one that lost its counters adapts
/// again.
/// </para>
/// <list type="bullet">
/// <item>The counters go through the counter funnel, so replacement effects
/// apply (Hardened Scales) and "one or more +1/+1 counters are put on this
/// creature" sees one placement.</item>
/// <item>A permanent that left the battlefield is a new object (CR 400.7):
/// nothing adapts and no event is published.</item>
/// </list>
/// </summary>
public static class AdaptAction
{
    /// <summary>
    /// <paramref name="permanent"/> adapts <paramref name="count"/>. Returns
    /// the number of counters put on it (0 when it already had one, or a
    /// replacement effect put none).
    /// </summary>
    public static int Adapt(
        Permanent permanent, int count, ReplacementBus? replacements = null, IEventBus? eventBus = null)
    {
        ArgumentNullException.ThrowIfNull(permanent);
        if (count <= 0 || permanent.Zone != ZoneType.Battlefield) return 0;

        var put = permanent.Counters.Count(CounterType.PlusOnePlusOne) > 0
            ? 0
            : CountersService.Add(permanent, CounterType.PlusOnePlusOne, count, replacements, eventBus);

        if ((permanent.Controller ?? permanent.Owner) is { } controller)
        {
            (eventBus ?? controller.Bus)?.Publish(
                new KeywordActionEvent(KeywordActionFamilies.Adapt, controller, count, [permanent]));
        }
        return put;
    }
}
