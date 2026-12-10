using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Players;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Adanto Vanguard (Ixalan, {1}{W}). Creature —
/// Vampire Soldier 1/1. Oracle text (verified against Scryfall):
///   "As long as this creature is attacking, it gets +2/+0.
///    Pay 4 life: This creature gains indestructible until end of turn.
///    (Damage and effects that say "destroy" don't destroy it.)"
///
/// The base shape (name, Creature, Vampire/Soldier subtypes, {1}{W}, 1/1)
/// is materialised from the embedded JSON definition
/// (<c>adanto-vanguard.json</c>) via
/// <see cref="CardDefinitionLoader.FromEmbeddedResource"/> +
/// <see cref="CardDefinitionFactory.Build"/>. The two printed behaviours
/// are layered on here — the JSON <c>AbilityDefinition</c> schema doesn't
/// express conditional static P/T effects or pay-life activated abilities,
/// so they live in the factory (same posture as the other JSON-backed
/// cards whose behaviour outgrows the schema, e.g.
/// <see cref="StormscaleScionFactory"/>).
///
/// ## Implemented (v1)
/// - <b>"As long as this creature is attacking, it gets +2/+0"
///   (CR 613.3c static P/T modifier)</b>: a
///   <see cref="Majik.Core.Effects.PtEffects.WhileAttacking"/>, made as the Vanguard enters the
///   battlefield and gone as it leaves (CR 611.3a). It applies +2/+0 (Layer 7c)
///   only while the Vanguard is an attacking creature, read from the combat the
///   game is running (<see cref="CombatState"/>) on every layer
///   pass, so the bonus appears on attacker declaration (CR 508.1) and lifts
///   when it leaves combat. Attacking it is 3/1.
/// - <b>"Pay 4 life: This creature gains indestructible until end of turn"
///   (CR 602 activated ability)</b>: an <see cref="ActivatedAbility"/> with
///   a single <see cref="PayLifeCost"/> of 4 (CR 119.4 — can't pay life you
///   don't have; gates activation). Resolution registers a
///   <see cref="AbilityEffects.GrantUntilEndOfTurn"/> granting "Indestructible"
///   (CR 702.12 / 613.1f Layer 6, expiring at cleanup CR 514.2) — same
///   grant primitive as <see cref="BorosCharmFactory"/> /
///   <see cref="SelflessSpiritFactory"/>. The ability has no mana
///   component and may be activated any number of times (CR 602.2a) while
///   the controller has ≥4 life.
/// </summary>
[CardName("Adanto Vanguard")]
public static class AdantoVanguardFactory
{
    public const string CardName = "Adanto Vanguard";
    public const string Slug = "adanto-vanguard";
    public const int Power = 1;
    public const int Toughness = 1;

    /// <summary>Power bonus while attacking (CR 613.3c).</summary>
    public const int AttackingPowerBonus = 2;

    /// <summary>Toughness bonus while attacking.</summary>
    public const int AttackingToughnessBonus = 0;

    /// <summary>Life paid to gain indestructible until end of turn (CR 119.4).</summary>
    public const int IndestructibleLifeCost = 4;

    /// <summary>Adanto Vanguard as a game builds it.</summary>
    public static Creature Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var card = Create(ctx.Owner);
        Permanent abilitySource = card;
        // "As long as this creature is attacking, it gets +2/+0." CR 611.3a, 613.4c.
        ctx.ContinuousEffectWhileOnBattlefield(card, () => PtEffects.WhileAttacking(
            source: abilitySource,
            power: AttackingPowerBonus,
            toughness: AttackingToughnessBonus));
        return card;
    }

    /// <summary>The printed shape and the pay-life ability, with no game to
    /// hold the static.</summary>
    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Base shape from the embedded JSON definition (name, Creature,
        // Vampire/Soldier subtypes, {1}{W}, 1/1). The JSON carries no
        // abilities — both printed behaviours are layered on below.
        var definition = CardDefinitionLoader.FromEmbeddedResource(Slug);
        var card = (Creature)CardDefinitionFactory.Build(definition, owner);
        Permanent abilitySource = card;

        // ----------------------------------------------------------------
        // "Pay 4 life: This creature gains indestructible until end of turn."
        // CR 602 activated ability. Cost = PayLifeCost(4) (CR 119.4 gates
        // on LifeTotal >= 4); resolution grants "Indestructible" as a
        // Layer-6 EOT keyword (CR 702.12 / 514.2). No mana component;
        // repeatable while the controller can pay (CR 602.2a).
        // ----------------------------------------------------------------
        var grantEffect = Effect.WithContext(
            $"{CardName}: gains indestructible until end of turn (CR 702.12)",
            rc =>
            {
                ResolvingGame.Effects(rc, null)?.Register(
                    AbilityEffects.GrantUntilEndOfTurn(abilitySource, "Indestructible"));
            });

        var indestructibleAbility = new ActivatedAbility(
            source: card,
            controller: owner,
            costs: new ICost[] { new PayLifeCost(IndestructibleLifeCost) },
            effects: new IEffect[] { grantEffect });

        card.AddAbility(indestructibleAbility);

        return card;
    }
}
