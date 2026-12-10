using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Costs;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Carrion Feeder (Scourge / Onslaught block, {B}).
///
/// Creature — Zombie 1/1. Oracle text:
///   "Carrion Feeder can't block.
///    Sacrifice another creature: Put a +1/+1 counter on Carrion Feeder."
///
/// ## Implemented (v1)
/// - 1/1 Zombie at {B}, owner/controller assigned.
/// - <b>Can't block (CR 509.1b)</b> — a
///   <see cref="CombatRestriction.CannotBlock"/> restriction, made as Carrion
///   Feeder enters the battlefield and gone as it leaves (CR 611.3a).
/// - <b>Activated ability</b>: cost =
///   <see cref="SacrificeAnotherCreatureCost"/>, effect = add 1
///   <see cref="CounterType.PlusOnePlusOne"/> counter to Carrion Feeder via
///   <see cref="CountersService.Add"/> (replacement-aware: Hardened Scales /
///   Doubling Season rewrite the count — CR 614).
///
/// ## Deferred (v1 gaps)
/// - <b>Sacrifice target prompt</b>:
///   <see cref="SacrificeAnotherCreatureCost.Target"/> must be set by the
///   agent before <c>Pay</c>; v1 falls back to the first eligible creature
///   (deterministic — same gap as Goblin Bombardment / Yawgmoth).
/// </summary>
[CardName("Carrion Feeder")]
public static class CarrionFeederFactory
{
    public const string CardName = "Carrion Feeder";

    /// <summary>Carrion Feeder as a game builds it.</summary>
    public static Creature Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var card = Build(ctx.Owner, ctx.Services.EventBus);
        Permanent source = card;

        // "Carrion Feeder can't block." CR 509.1b, 611.3a.
        ctx.ContinuousEffectWhileOnBattlefield(card, () => RuleEffects.Cant(
            CombatRestriction.CannotBlock,
            target: source,
            untilEndOfTurn: false));
        return card;
    }

    /// <summary>The printed shape and the sacrifice ability, with no game to
    /// hold the restriction.</summary>
    public static Creature Create(Player owner) => Build(owner, eventBus: null);

    private static Creature Build(Player owner, IEventBus? eventBus)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: CardName,
            manaCost: "{B}",
            power: 1,
            toughness: 1,
            subtypes: new[] { CardSubtype.Zombie });
        Permanent abilitySource = card;

        card.SetOwner(owner);
        card.SetController(owner);

        // ----------------------------------------------------------------
        // Sacrifice another creature: Put a +1/+1 counter on Carrion Feeder.
        // CR 602 (activated abilities) + CR 614 (replacement effects on
        // counter placement).
        // ----------------------------------------------------------------
        // CR 701.16a — thread the engine bus into the sacrifice cost so the
        // sacrificed creature fires PermanentSacrificedEvent and "whenever you
        // sacrifice …" aristocrat payoffs trigger on this sac outlet.
        var sacrificeCost = SacrificeAnotherCreatureCost.ACreature(card, eventBus);

        var ability = new CarrionFeederAbility(
            source: card,
            controller: owner,
            sacrificeCost: sacrificeCost,
            counterEffect: Effect.WithContext(
                "Carrion Feeder: put a +1/+1 counter on it",
                rc => CountersService.Add(abilitySource, CounterType.PlusOnePlusOne, 1, ResolvingGame.Replacements(rc, null), ResolvingGame.EventBus(rc, null))));

        card.AddAbility(ability);
        return card;
    }
}

/// <summary>
/// Carrion Feeder's sole activated ability — sacrifice another creature to
/// place a +1/+1 counter on itself. Subclasses <see cref="ActivatedAbility"/>
/// so the sacrifice cost is reachable from tests / bots that want to
/// pre-set <see cref="SacrificeAnotherCreatureCost.Target"/>.
/// </summary>
public sealed class CarrionFeederAbility : ActivatedAbility
{
    /// <summary>
    /// The sacrifice cost on the ability — exposed so callers can pre-set
    /// <see cref="SacrificeAnotherCreatureCost.Target"/> before activation.
    /// </summary>
    public SacrificeAnotherCreatureCost SacrificeChoice { get; }

    internal CarrionFeederAbility(
        Creature source,
        Player controller,
        SacrificeAnotherCreatureCost sacrificeCost,
        IEffect counterEffect)
        : base(
            source: source,
            controller: controller,
            costs: new ICost[] { sacrificeCost },
            effects: new[] { counterEffect })
    {
        SacrificeChoice = sacrificeCost;
    }
}
