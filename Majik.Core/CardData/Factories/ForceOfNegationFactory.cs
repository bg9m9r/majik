using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Spells;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Force of Negation (Modern Horizons, {1}{U}{U}).
///
/// Instant. Oracle text:
///   "If it's not your turn, you may exile a blue card from your hand
///    rather than pay this spell's mana cost.
///    Counter target noncreature spell."
///
/// Implemented in v1:
///   * Instant card shape ({1}{U}{U}, Blue) — built via the fluent
///     <see cref="CardDef"/> DSL.
///   * Counter target noncreature spell — <see cref="BuildDefinition"/>
///     builds a SpellDefinition whose effect ignores creature spells at
///     resolution time (CR 608.2b).
///   * Pitch alternative cost (<see cref="Majik.Core.Costs.PitchAlternativeCost"/>).
///   * Bot probe — <see cref="PitchAltCostProbe"/> recognizes this card.
/// </summary>
[CardName("Force of Negation")]
public static class ForceOfNegationFactory
{
    public const string CardName = "Force of Negation";

    public static CardDef Define() => CardDef.Instant(CardName, "{1}{U}{U}");

    public static Instant Create(Player owner) =>
        (Instant)CardDefRuntime.Build(Define(), owner);

    /// <summary>Build the "counter target noncreature spell. If that spell is
    /// countered this way, exile it instead of putting it into its owner's
    /// graveyard" SpellDefinition: the typed counter the template binds
    /// (<see cref="Majik.Core.CardData.SpellTemplates.Templates.Counter.CounterSpellFactory"/>),
    /// with the countered spell exiled (CR 701.6a, 614.1a). The type is checked
    /// again on resolution (CR 608.2b).</summary>
    public static SpellDefinition BuildDefinition(Func<object, object> targetResolver, Majik.Core.Stack.Stack? stack) =>
        Majik.Core.CardData.SpellTemplates.Templates.Counter.CounterSpellFactory.CounterTypedSpell(
            targetResolver, stack, requireNonCreature: true, destination: ZoneType.Exile,
            targetDescription: "target noncreature spell");
}
