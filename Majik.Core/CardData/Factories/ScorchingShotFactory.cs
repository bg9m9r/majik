using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.Targeting;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Scorching Shot (Champions of Kamigawa, {R}{R}).
///
/// Sorcery. Oracle text:
///   "Scorching Shot deals 5 damage to target creature."
///
/// ## Implementation
///
/// Same shape as <see cref="FlameSlashFactory"/> (a Sorcery dealing fixed
/// damage to a single target creature) but priced at {R}{R} with a 5-damage
/// payload.
///
/// - <b>Sorcery</b> shape, mana cost {R}{R} (double red).
/// - Single 1..1 "target creature" request (CR 115.1 — creatures only;
///   players and planeswalkers are not legal targets).
/// - On resolution deals <see cref="Damage"/> (5) damage to the chosen
///   target creature via <see cref="Fx.DealDamageAny"/> (CR 119.2).
/// - CR 608.2b — if the resolved target is not a creature (e.g. it left the
///   battlefield after targeting), the effect is a no-op rather than
///   redirecting the damage elsewhere.
/// </summary>
[CardName("Scorching Shot")]
public static class ScorchingShotFactory
{
    public const string CardName = "Scorching Shot";
    public const string PrintedManaCost = "{R}{R}";
    public const int Damage = 5;

    /// <summary>CardDef DSL — card shape only (Sorcery, {R}{R}).
    /// Damage body is supplied at cast time via
    /// <see cref="BuildSpellDefinition"/> (the runtime needs the caller's
    /// target resolver from the <see cref="GameContext"/>).</summary>
    public static Sorcery Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Sorcery(CardName, PrintedManaCost);
        card.SetOwner(owner);
        card.SetController(owner);
        return card;
    }

    /// <summary>
    /// Build the <see cref="SpellDefinition"/> used when Scorching Shot is
    /// cast. Single 1..1 "target creature" request; on resolution deals
    /// <see cref="Damage"/> (5) damage to the chosen creature through
    /// <see cref="Fx.DealDamageAny"/>.
    ///
    /// CR 608.2b — if the resolved object is not a creature (illegal target
    /// due to a zone change or type change after targeting), the effect is
    /// silently skipped.
    /// </summary>
    /// <param name="resolver">Target resolver supplied by the caller's
    /// <see cref="GameContext"/> (chosen target token → live game
    /// object).</param>
    public static SpellDefinition BuildSpellDefinition(Func<object, object> resolver)
    {
        ArgumentNullException.ThrowIfNull(resolver);

        return new SpellDefinition(
            Modes: Array.Empty<string>(),
            HasVariableX: false,
            TargetRequests: new[]
            {
                TargetRequest.For(TargetSpec.Creature()),
            },
            EffectFactory: chosen =>
            {
                var target = resolver(chosen.Targets[0][0]);
                return new IEffect[]
                {
                    Fx.Inline("Scorching Shot: 5 damage to target creature", () =>
                    {
                        // CR 608.2b — only creatures are legal targets.
                        if (target is not Permanent creature || !creature.IsEffectivelyCreature()) return;
                        Fx.DealDamageAny(creature, Damage);
                    }),
                };
            });
    }
}
