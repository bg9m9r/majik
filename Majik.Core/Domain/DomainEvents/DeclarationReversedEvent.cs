using Majik.Core.Events;
using Majik.Core.Players;

namespace Majik.Core.Domain.DomainEvents;

/// <summary>
/// CR 732.1 — an attack or block declaration could not be completed (its cost
/// was not paid) and was reversed. No ability triggers on it: an undone action
/// causes nothing.
/// </summary>
public class DeclarationReversedEvent : GameEvent
{
    /// <summary>The player who was declaring.</summary>
    public Player By { get; }

    /// <summary>The step of CR 508.1 or 509.1 that could not be completed.</summary>
    public string Rule { get; }

    public string Reason { get; }

    public DeclarationReversedEvent(Player by, string rule, string reason)
    {
        By = by ?? throw new ArgumentNullException(nameof(by));
        Rule = rule;
        Reason = reason;
    }
}
