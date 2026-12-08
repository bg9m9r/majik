using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Events;
using Majik.Core.Players;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Wrenn's Resolve ({1}{R}, Sorcery).
///
/// Oracle text: "Exile the top two cards of your library. Until the end of
/// your next turn, you may play those cards." The same instruction as
/// <see cref="RecklessImpulseFactory"/>.
///
/// ## Deferred (v1 gaps)
/// - A cast in a real game has no rules yet, and "play" does not cover lands:
///   #3789 and #3617. <see cref="UnsupportedSpells"/> refuses the card.
/// </summary>
[CardName("Wrenn's Resolve")]
public static class WrennsResolveFactory
{
    public const string CardName = "Wrenn's Resolve";
    public const string PrintedManaCost = "{1}{R}";

    public static Sorcery Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Sorcery(CardName, PrintedManaCost);
        card.SetOwner(owner);
        card.SetController(owner);
        return card;
    }

    /// <summary>The resolve effect, Reckless Impulse's.</summary>
    public static IReadOnlyList<IEffect> BuildResolveEffect(Player caster, IEventBus? eventBus = null) =>
        RecklessImpulseFactory.BuildResolveEffect(caster, eventBus);
}
