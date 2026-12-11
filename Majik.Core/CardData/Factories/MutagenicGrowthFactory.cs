using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Targeting;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Mutagenic Growth (New Phyrexia, {G/P}).
///
/// Instant. Oracle text:
///   "({G/P} can be paid with either {G} or 2 life.)
///    Target creature gets +2/+2 until end of turn."
///
/// ## Implemented (v1)
/// - Instant card with printed mana cost {G/P}, and a "Phyrexian" marker.
/// - Phyrexian mana (CR 107.4f): each {G/P} is paid with its colour or 2 life, the
///   player's choice as for any cost.
/// - <see cref="BuildDefinition"/> wires the resolve effect:
///   1..1 "target creature" TargetRequest. On resolve: register a
///   <see cref="Majik.Core.Effects.PtEffects.PumpUntilEndOfTurn"/>(+2, +2) on the target
///   creature's <see cref="Creature.ActiveEffects"/> (CR 514.2 —
///   "until end of turn"). CR 608.2b: target not on battlefield → no-op.
/// </summary>
[CardName("Mutagenic Growth")]
public static class MutagenicGrowthFactory
{
    public const string CardName = "Mutagenic Growth";

    /// <summary>
    /// The printed mana cost, Phyrexian pips kept (CR 107.4f): each is paid with
    /// mana of its colour or 2 life when the spell is cast (ManaPaymentResolver,
    /// #3885).
    /// </summary>
    public const string PrintedManaCost = "{G/P}";

    /// <summary>CardDef DSL — card shape only. CR 107.4f Phyrexian marker
    /// is wired via <see cref="CardDefBuilder.WithKeyword"/>; the pump
    /// SpellDefinition lives in <see cref="BuildDefinition"/>.</summary>
    public static CardDef Define() => CardDef
        .Instant(CardName, PrintedManaCost)
        .WithKeyword("Phyrexian");

    public static Instant Create(Player owner) =>
        (Instant)CardDefRuntime.Build(Define(), owner);

    /// <summary>
    /// Build the "target creature gets +2/+2 until end of turn" SpellDefinition.
    ///
    /// On resolve: validates target is still a Creature on the Battlefield
    /// (CR 608.2b — illegal target → no-op). When valid, registers a
    /// <see cref="Majik.Core.Effects.PtEffects.PumpUntilEndOfTurn"/>(+2, +2) on the target's
    /// <see cref="Creature.ActiveEffects"/> (CR 514.2 — expires at EOT).
    /// When ActiveEffects is null (shape-only tests), the registration is
    /// a no-op. Mirrors <see cref="DismemberFactory.BuildDefinition"/>
    /// modulo the sign of the pump.
    /// </summary>
    public static SpellDefinition BuildDefinition() =>
        new(
            Modes: Array.Empty<string>(),
            HasVariableX: false,
            TargetRequests: new[]
            {
                TargetRequest.For(TargetSpec.Creature()),
            },
            EffectFactory: p =>
            {
                var raw = p.Targets[0][0];
                return new IEffect[]
                {
                    new Effect(
                        "Mutagenic Growth — target creature gets +2/+2 until end of turn",
                        () => Resolve(raw)),
                };
            });

    private static void Resolve(object raw)
    {
        // CR 608.2b — target must still be a creature on the battlefield.
        if (raw is not Permanent target || !target.IsEffectivelyCreature()) return;
        if (target.Zone != ZoneType.Battlefield) return;

        // Register a +2/+2 EOT-scoped Layer 7c effect on the target creature.
        // Same pattern as DismemberFactory / GuideOfSoulsFactory. When
        // ActiveEffects is null (shape tests without a live
        // ContinuousEffectsService), the effect registration is a no-op.
        if (target.ActiveEffects == null) return;
        target.ActiveEffects.Register(PtEffects.PumpUntilEndOfTurn(target, 2, 2));
    }
}
