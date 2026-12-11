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
/// Named-card factory for Dismember (New Phyrexia, {1}{B/P}{B/P}).
///
/// Instant. Oracle text:
///   "({B/P} can be paid with either {B} or 2 life each.)
///    Target creature gets -5/-5 until end of turn."
///
/// ## Implemented (v1)
/// - Instant card with printed mana cost {1}{B/P}{B/P}.
/// - Phyrexian mana (CR 107.4f): each {B/P} is paid with its colour or 2 life, the
///   player's choice as for any cost.
/// - Structural Phyrexian mana marker via <see cref="KeywordAbility"/>("Phyrexian").
/// - <see cref="BuildDefinition"/> wires the resolve effect:
///   1..1 "target creature" TargetRequest. On resolve: register a
///   <see cref="Majik.Core.Effects.PtEffects.PumpUntilEndOfTurn"/>(-5, -5) on the target creature's
///   <see cref="Creature.ActiveEffects"/> (CR 514.2 — "until end of turn").
///   CR 608.2b: target not on battlefield → no-op.
/// </summary>
[CardName("Dismember")]
public static class DismemberFactory
{
    public const string CardName = "Dismember";

    /// <summary>
    /// The printed mana cost, Phyrexian pips kept (CR 107.4f): each is paid with
    /// mana of its colour or 2 life when the spell is cast (ManaPaymentResolver,
    /// #3885).
    /// </summary>
    public const string PrintedManaCost = "{1}{B/P}{B/P}";

    /// <summary>CardDef DSL — card shape only. CR 107.4f Phyrexian marker
    /// (the two {B/P} pips) is wired via <see cref="CardDefBuilder.WithKeyword"/>;
    /// the -5/-5 pump SpellDefinition lives in <see cref="BuildDefinition"/>.</summary>
    public static CardDef Define() => CardDef
        .Instant(CardName, PrintedManaCost)
        .WithKeyword("Phyrexian");

    public static Instant Create(Player owner) =>
        (Instant)CardDefRuntime.Build(Define(), owner);

    /// <summary>
    /// Build the "target creature gets -5/-5 until end of turn" SpellDefinition.
    ///
    /// On resolve: validates target is still a Creature on the Battlefield
    /// (CR 608.2b — illegal target → no-op). When valid, registers a
    /// <see cref="Majik.Core.Effects.PtEffects.PumpUntilEndOfTurn"/>(-5, -5) on the target's
    /// <see cref="Creature.ActiveEffects"/> (CR 514.2 — expires at EOT).
    /// When ActiveEffects is null (shape-only tests), the registration is
    /// a no-op.
    /// </summary>
    public static SpellDefinition BuildDefinition() =>
        new(
            Modes: Array.Empty<string>(),
            HasVariableX: false,
            TargetRequests: new[]
            {
                TargetRequest.For(TargetSpec.Creature(), BotIntent.Removal, bringsItsPool: true),
            },
            EffectFactory: p =>
            {
                var raw = p.Targets[0][0];
                return new IEffect[]
                {
                    new Effect(
                        "Dismember — target creature gets -5/-5 until end of turn",
                        () => Resolve(raw)),
                };
            });

    private static void Resolve(object raw)
    {
        // CR 608.2b — target must still be a creature on the battlefield.
        if (raw is not Permanent target || !target.IsEffectivelyCreature()) return;
        if (target.Zone != ZoneType.Battlefield) return;

        // Register a -5/-5 EOT-scoped Layer 7c effect on the target creature.
        // Same pattern as TheMeathookMassacreFactory / EarthshakerKhenraFactory.
        // When ActiveEffects is null (shape tests without a live
        // ContinuousEffectsService), the effect registration is a no-op.
        if (target.ActiveEffects == null) return;
        target.ActiveEffects.Register(PtEffects.PumpUntilEndOfTurn(target, -5, -5));
    }
}
