using Majik.Core.Players;

namespace Majik.Core.Effects;

/// <summary>
/// A "would happen" event that replacement effects can change (CR 614, 615),
/// described well enough for CR 616.1: who it affects, and what would happen.
/// Every intent the <see cref="ReplacementBus"/> carries implements it.
/// </summary>
public interface IReplaceableEvent
{
    /// <summary>CR 616.1 — the affected player, or the controller (else the
    /// owner) of the affected object: who orders the replacements.</summary>
    Player? AffectedPlayer { get; }

    /// <summary>What would happen, as <see cref="AffectedPlayer"/> reads it.
    /// Two orders that end in the same words are no choice.</summary>
    string Outcome { get; }

    /// <summary>What happens instead when a replacement cancels the event.</summary>
    string CancelledOutcome { get; }

    /// <summary>How good <see cref="Outcome"/> is for
    /// <see cref="AffectedPlayer"/>, higher is better: the order offered first,
    /// and taken when nobody is asked.</summary>
    int Preference { get; }

    /// <summary><see cref="Preference"/> of a cancelled event.</summary>
    int CancelledPreference => 0;
}
