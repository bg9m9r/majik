using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Primitives;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Goblin Bombardment (Tempest, reprinted many
/// times). Enchantment — {1}{R}. Oracle text:
///
///   "Sacrifice a creature: This enchantment deals 1 damage to any target."
///
/// - <b>Activated ability</b> with one cost
///   (<see cref="SacrificeAnotherCreatureCost"/>) and one effect: 1 damage to
///   the target chosen as the ability is activated (CR 602.2b, 601.2c).
///   Because the enchantment itself is non-creature, "another" is trivially
///   satisfied — same cost class as Yawgmoth.
/// - "Any target" is a creature, a player or a planeswalker (CR 115.4); the
///   target is re-checked on resolution and an illegal one is not dealt
///   damage (CR 608.2b).
/// </summary>
[CardName("Goblin Bombardment")]
public static class GoblinBombardmentFactory
{
    /// <summary>
    /// The live game's build (#3683): the sacrifice cost publishes
    /// <see cref="PermanentSacrificedEvent"/> on the game's event bus (CR
    /// 701.16a), so "whenever a player sacrifices" payoffs see this outlet.
    /// </summary>
    public static Enchantment Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return Build(ctx.Owner, ctx.Services.EventBus);
    }

    /// <summary>Construct Goblin Bombardment with its activated ability.</summary>
    public static Enchantment Create(Player owner) => Build(owner, eventBus: null);

    private static Enchantment Build(Player owner, IEventBus? eventBus)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var goblin = new Enchantment("Goblin Bombardment", "{1}{R}");
        goblin.SetOwner(owner);
        goblin.SetController(owner);
        goblin.AddAbility(new GoblinBombardmentAbility(goblin, owner, SacrificeAnotherCreatureCost.ACreature(goblin, eventBus)));
        return goblin;
    }
}

/// <summary>
/// Goblin Bombardment's only activated ability. The sacrifice cost is exposed
/// so callers can pre-set <see cref="SacrificeAnotherCreatureCost.Target"/>.
/// </summary>
public sealed class GoblinBombardmentAbility : ActivatedAbility
{
    private const string AnyTarget = "any";

    /// <summary>The single sacrifice cost on the ability.</summary>
    public SacrificeAnotherCreatureCost SacrificeChoice { get; }

    internal GoblinBombardmentAbility(Enchantment source, Player controller, SacrificeAnotherCreatureCost sacrificeCost)
        : base(
            source: source,
            controller: controller,
            costs: new ICost[] { sacrificeCost },
            effects: new IEffect[]
            {
                new Effect(
                    "Goblin Bombardment: 1 damage to any target",
                    ctx =>
                    {
                        // CR 608.2b — the target chosen on activation is
                        // re-checked: a permanent that left the battlefield
                        // (or is no longer a creature or planeswalker) is
                        // illegal and is dealt no damage.
                        if (ctx.ChosenTargets is not { Count: > 0 } chosen || chosen[0].Count == 0)
                            return ValueTask.CompletedTask;
                        var target = chosen[0][0];
                        // CR 120.3 / 306.7 — damage to a player, a creature or
                        // a planeswalker (loyalty is removed).
                        if (Definitions.TargetFilters.Matches(AnyTarget, target)) Fx.DealDamageAny(target, 1);
                        return ValueTask.CompletedTask;
                    }),
            },
            // CR 115.4 — "any target": a creature, a player, a planeswalker or
            // a battle; the shared gatherer offers exactly those.
            targetRequests: new[] { Definitions.TargetFilters.ToTargetRequest(AnyTarget, "deal 1 damage") },
            rebindSafe: true)
    {
        SacrificeChoice = sacrificeCost;
    }
}
