using Majik.Core.Players;

namespace Majik.Core.Effects;

/// <summary>
/// CR 614 / CR 119.7 — "would gain life" intent: every gain (an effect,
/// lifelink, CR 702.15b) is offered to the player's <see cref="ReplacementBus"/>
/// before the total changes. A replacement can scale the gain, turn it into
/// something else, or stop it ("can't gain life", <see cref="CantGainLife"/>).
/// </summary>
public sealed record LifeGainIntent(Player Target, int Amount) : IReplaceableEvent
{
    Player? IReplaceableEvent.AffectedPlayer => Target;

    string IReplaceableEvent.Outcome =>
        Amount > 0 ? $"{Target.Name} gains {Amount} life" : $"{Target.Name} gains no life";

    string IReplaceableEvent.CancelledOutcome => $"{Target.Name} gains no life";

    int IReplaceableEvent.Preference => Amount;
}
