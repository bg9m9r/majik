using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Targeting;
using Majik.Core.Zones;

namespace Majik.Core.Abilities;

/// <summary>
/// Rule 603.7: a one-shot triggered ability created by another effect
/// ("at the beginning of the next end step, sacrifice it"). Auto-unregistered
/// from <see cref="TriggerManager"/> after firing.
///
/// Active in every zone by default — these abilities exist outside the
/// permanent zone restriction of normal triggers (603.7d).
///
/// <para>CR 603.7c — it says what it was created for (<see cref="About"/>): an
/// ability that acts on objects affects each only while it is still that
/// object, and resolves doing nothing once none is.</para>
/// </summary>
public class DelayedTriggeredAbility : TriggeredAbility
{
    private static readonly IReadOnlySet<ZoneType> AllZones =
        new HashSet<ZoneType>(Enum.GetValues<ZoneType>());

    public DelayedTriggeredAbility(
        object source,
        Player controller,
        ITriggerCondition condition,
        About about,
        IEnumerable<ITarget>? targets = null,
        IEnumerable<IEffect>? effects = null,
        Func<bool>? interveningIf = null,
        IEnumerable<TargetRequest>? targetRequests = null)
        : base(source, controller, condition, targets, effects, interveningIf,
               activeZones: AllZones, targetRequests: targetRequests)
    {
        About = about ?? throw new ArgumentNullException(nameof(about));
        SourceObjectWhenCreated = (source as Card)?.Ref;
        SourceTransformsWhenCreated = (source as Card)?.MdfcState?.TransformCount;
    }

    /// <summary>
    /// CR 603.7 / 608.2h — the object the source was when this ability was
    /// created. It triggers and resolves as an ability of that object: if the
    /// card has moved since, what it asks about its source is that object's last
    /// known information, on a later turn too, never a later object's.
    /// </summary>
    private protected override ObjectRef? SourceObjectWhenCreated { get; }

    private protected override int? SourceTransformsWhenCreated { get; }

    /// <summary>CR 603.7c — the objects this ability was created for.</summary>
    public About About { get; }

    private protected override bool HasNothingLeftToActOn => About.HasNothingLeftToActOn;

    // CR 608.2h — it may still ask about them once they are gone.
    private protected override IEnumerable<ObjectRef> AlsoHeld =>
        SourceObjectWhenCreated is { } source
            ? About.Named.Select(o => o.Ref).Append(source)
            : About.Named.Select(o => o.Ref);
}
