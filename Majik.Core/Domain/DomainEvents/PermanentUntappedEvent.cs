using Majik.Core.Cards;
using Majik.Core.Events;

namespace Majik.Core.Domain.DomainEvents;

/// <summary>
/// CR 701.26b — a permanent became untapped. Published once per real untap by
/// <see cref="Permanent.Untap()"/>. A permanent that enters untapped did not
/// become untapped (CR 603.2e), nor did one whose stun counter was removed
/// instead (CR 122.1d), nor one in a reversed payment (CR 732.1).
/// </summary>
public class PermanentUntappedEvent : GameEvent
{
    /// <summary>The permanent that just became untapped.</summary>
    public Permanent Permanent { get; }

    public PermanentUntappedEvent(Permanent permanent)
    {
        Permanent = permanent ?? throw new ArgumentNullException(nameof(permanent));
    }
}
