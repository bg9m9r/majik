using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Players;

namespace Majik.Core.Domain.DomainEvents;

/// <summary>
/// CR 732.1 — a proposed cast could not be completed, or its player backed out,
/// and was reversed. No ability triggers on it: an undone action causes nothing.
/// </summary>
public class CastReversedEvent : GameEvent
{
    public ICard Card { get; }

    public Player Caster { get; }

    /// <summary>The step of CR 601.2 that could not be completed.</summary>
    public string Rule { get; }

    public string Reason { get; }

    /// <summary>What the reversal left in place, and why (CR 732.1: mana
    /// abilities that need not, or may not, be reversed). Empty: the game is as
    /// it was before the cast was proposed.</summary>
    public IReadOnlyList<string> Kept { get; }

    public CastReversedEvent(ICard card, Player caster, string rule, string reason, IReadOnlyList<string> kept)
    {
        Card = card ?? throw new ArgumentNullException(nameof(card));
        Caster = caster ?? throw new ArgumentNullException(nameof(caster));
        Rule = rule;
        Reason = reason;
        Kept = kept;
    }
}
