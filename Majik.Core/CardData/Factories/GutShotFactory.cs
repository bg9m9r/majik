using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Primitives;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Targeting;
using Majik.Core.ValueObjects;
namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Gut Shot (New Phyrexia, {R/P}).
///
/// Instant. Oracle text:
///   "({R/P} can be paid with either {R} or 2 life.)
///    Gut Shot deals 1 damage to any target."
///
/// ## Implemented (v1)
/// - Instant card with printed mana cost {R/P}, and a "Phyrexian" marker.
/// - Phyrexian mana (CR 107.4f): each {R/P} is paid with its colour or 2 life, the
///   player's choice as for any cost.
/// - <see cref="BuildDefinition"/> wires the resolve effect:
///   1..1 "any target" TargetRequest (Player / Creature / Planeswalker).
///   On resolve: deal 1 damage via <see cref="OracleSpellBinder.DealDamage"/>.
/// </summary>
[CardName("Gut Shot")]
public static class GutShotFactory
{
    public const string CardName = "Gut Shot";

    /// <summary>
    /// The printed mana cost, Phyrexian pips kept (CR 107.4f): each is paid with
    /// mana of its colour or 2 life when the spell is cast (ManaPaymentResolver,
    /// #3885).
    /// </summary>
    public const string PrintedManaCost = "{R/P}";

    /// <summary>CardDef DSL — card shape only. CR 107.4f Phyrexian marker
    /// is wired via <see cref="CardDefBuilder.WithKeyword"/>; the damage
    /// body lives in <see cref="BuildDefinition"/>.</summary>
    public static CardDef Define() => CardDef
        .Instant(CardName, PrintedManaCost)
        .WithKeyword("Phyrexian");

    public static Instant Create(Player owner) =>
        (Instant)CardDefRuntime.Build(Define(), owner);

    /// <summary>
    /// Build the "deal 1 damage to any target" SpellDefinition.
    /// Target is 1..1 "any target" (Player, Creature, or Planeswalker).
    /// On resolve: 1 damage via <see cref="OracleSpellBinder.DealDamage"/>.
    /// </summary>
    public static SpellDefinition BuildDefinition() =>
        new(
            Modes: Array.Empty<string>(),
            HasVariableX: false,
            TargetRequests: new[]
            {
                TargetRequest.For(TargetSpec.AnyTarget()),
            },
            EffectFactory: p =>
            {
                var raw = p.Targets[0][0];
                return new IEffect[]
                {
                    Fx.Inline(
                        "Gut Shot — deals 1 damage to any target",
                        () => Fx.DealDamage(raw, 1)),
                };
            });
}
