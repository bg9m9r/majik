using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Combat;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Shared builder for the "attack-tax paywall" enchantment family (CR 508.1g —
/// Ghostly Prison / Propaganda / Sphere of Safety): "Creatures can't attack you
/// [or planeswalkers you control] unless their controller pays {cost} for each
/// creature attacking you."
///
/// Builds the <see cref="Enchantment"/> and, while it is on the battlefield,
/// keeps a <see cref="PayPerAttackerRestriction"/> on the game's attack
/// restrictions (<see cref="GameServices.AttackRestrictions"/>; #3728: these
/// used to go on the ambient registry when the card was built, which the
/// running game replaced, so no tax was ever charged). The restriction
/// protects the enchantment's controller (CR 109.5, "you"), read when it
/// enters and again on a control change. <see cref="CombatFlow"/> charges the
/// per-attacker cost at declare-attackers.
/// </summary>
internal static class AttackTaxPaywallBuilder
{
    /// <summary>A flat {N} per attacker paywall (Ghostly Prison, Propaganda),
    /// on the game's attack restrictions while the enchantment is on the
    /// battlefield (CR 611.3a), protecting its controller.</summary>
    public static Enchantment BuildFlat(CardBuildContext ctx, string cardName, string manaCost, int genericPerAttacker)
    {
        var cost = Majik.Core.ValueObjects.ManaCost.Zero.AddGenericCost(genericPerAttacker);
        return Build(ctx, cardName, manaCost, ench =>
            PayPerAttackerRestriction.FlatMana(CardBuildContext.ControllerOf(ench), cost,
                isActive: () => ench.Zone == ZoneType.Battlefield));
    }

    /// <summary>A paywall whose per-attacker cost is computed at each
    /// declare-attackers step from the controller (Sphere of Safety).</summary>
    public static Enchantment BuildDynamic(
        CardBuildContext ctx,
        string cardName,
        string manaCost,
        Func<Player, int> genericPerAttacker,
        bool protectsPlaneswalkers)
    {
        return Build(ctx, cardName, manaCost, ench =>
            PayPerAttackerRestriction.Dynamic(
                CardBuildContext.ControllerOf(ench),
                costPerAttacker: () => Majik.Core.ValueObjects.ManaCost.Zero
                    .AddGenericCost(System.Math.Max(0, genericPerAttacker(CardBuildContext.ControllerOf(ench)))),
                protectsPlaneswalkers: protectsPlaneswalkers,
                isActive: () => ench.Zone == ZoneType.Battlefield));
    }

    private static Enchantment Build(CardBuildContext ctx, string cardName, string manaCost,
        Func<Permanent, PayPerAttackerRestriction> restriction)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var ench = new Enchantment(cardName, manaCost);
        Permanent source = ench;
        ench.SetOwner(ctx.Owner);
        ench.SetController(ctx.Owner);
        var registry = ctx.Services.AttackRestrictions;
        ctx.WhileOnBattlefield(ench, () =>
        {
            var r = restriction(source);
            registry.Register(r);
            return () => registry.Unregister(r);
        });
        return ench;
    }
}
