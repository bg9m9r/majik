using Majik.Core.Events;
using Majik.Core.Players;

namespace Majik.Core.Domain.DomainEvents;

/// <summary>
/// CR 602.2, 732.1 — a proposed activation could not be completed, or its
/// player backed out, and was reversed. No ability triggers on it: an undone
/// action causes nothing.
/// </summary>
public class ActivationReversedEvent : GameEvent
{
    /// <summary>The object whose ability was being activated.</summary>
    public object Source { get; }

    public Player Activator { get; }

    /// <summary>The step of CR 602.2 / 601.2 that could not be completed.</summary>
    public string Rule { get; }

    public string Reason { get; }

    /// <summary>What the reversal left in place, and why (CR 732.1: mana
    /// abilities that need not, or may not, be reversed). Empty: the game is as
    /// it was before the activation was proposed.</summary>
    public IReadOnlyList<string> Kept { get; }

    public ActivationReversedEvent(object source, Player activator, string rule, string reason, IReadOnlyList<string> kept)
    {
        Source = source ?? throw new ArgumentNullException(nameof(source));
        Activator = activator ?? throw new ArgumentNullException(nameof(activator));
        Rule = rule;
        Reason = reason;
        Kept = kept;
    }
}
