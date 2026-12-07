using Majik.Core.Players;

namespace Majik.Core.Effects;

/// <summary>
/// CR 614 / CR 119.3 — "would lose life" intent: every loss (an effect, a
/// payment, CR 119.4, and damage, CR 120.3a) is offered to the player's
/// <see cref="ReplacementBus"/> before the total changes. A "can't lose life"
/// is a prohibition (CR 119.8), and while one applies the player can't pay life
/// either (<see cref="Majik.Core.Rules.LifePayment.CanPay"/>).
/// </summary>
public sealed record LifeLossIntent(Player Target, int Amount) : IReplaceableEvent
{
    Player? IReplaceableEvent.AffectedPlayer => Target;

    string IReplaceableEvent.Outcome =>
        Amount > 0 ? $"{Target.Name} loses {Amount} life" : $"{Target.Name} loses no life";

    string IReplaceableEvent.CancelledOutcome => $"{Target.Name} loses no life";

    int IReplaceableEvent.Preference => -Amount;
}
