using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Mana;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.ValueObjects;

namespace Majik.Core.Costs;

/// <summary>
/// The mana part of an activated ability's cost (CR 602.2b, 601.2g-h), and
/// how it is paid when the floating pool does not already cover it.
///
/// Casting pays from the pool and the player's untapped mana sources; an
/// activated ability's <see cref="ManaCostCost"/> used to be checked and paid
/// against the floating pool only, so a person with an empty pool was never
/// offered such an ability (#3692). The offer and the payment both use this
/// type, so an ability offered is one the payment can pay.
/// </summary>
public static class ActivationMana
{
    /// <summary>The ability's mana cost as <paramref name="payer"/> pays it
    /// (<see cref="ManaCostCost.CostFor"/>: a channel land's reduction for
    /// legendary creatures, #3717), or null when it has none or more than one
    /// mana cost component (left to the pool-only path).</summary>
    public static ManaCost? ManaPart(IEnumerable<ICost> costs, Player? payer)
    {
        var mana = costs.OfType<ManaCostCost>().ToList();
        if (mana.Count != 1) return null;
        var cost = mana[0].CostFor(payer);
        return cost.TotalValue > 0 ? cost : null;
    }

    /// <summary>The costs other than the mana cost.</summary>
    public static IReadOnlyList<ICost> NonMana(IEnumerable<ICost> costs)
        => costs.Where(c => c is not ManaCostCost).ToList();

    /// <summary>
    /// The ability's own source when its cost taps or sacrifices it: that
    /// permanent cannot also be tapped for mana to pay the same cost.
    /// </summary>
    public static ICard? SourceSpentByCost(IEnumerable<ICost> costs, ICard? source)
        => source is not null && costs.OfType<AdditionalCost>().Any(c =>
                (c.CostType is AdditionalCostType.Tap or AdditionalCostType.Sacrifice)
                && ReferenceEquals(c.Permanent, source))
            ? source
            : null;

    /// <summary>
    /// CR 601.2g / 605.3a — make sure the floating pool holds the ability's
    /// mana cost before its costs are paid. When the pool already covers the
    /// cost, or the ability has no single mana cost, or its other costs cannot
    /// be paid, nothing happens (the activation then succeeds or fails as
    /// before). Otherwise the player is asked for mana sources, exactly as for
    /// a spell; an empty answer means "auto-pay", and the chosen sources' mana
    /// abilities are activated into the pool. Returns false only when the
    /// player cancelled.
    /// </summary>
    public static async Task<bool> EnsureInPoolAsync(
        Player actor,
        IActivatedAbility ability,
        IReadOnlyList<ICost> costs,
        IPlayerAgent agent,
        GameContext ctx,
        ManaPaymentResolver resolver,
        CancellationToken ct = default)
    {
        var source = ability.Source as ICard;
        var spend = ManaSpendContext.ForAbilityCost(source);
        var payment = new CostPayment();
        if (payment.CanPayCosts(actor, costs, spend)) return true;
        if (ManaPart(costs, actor) is not { } mana) return true;
        if (!payment.CanPayCosts(actor, NonMana(costs), spend)) return true;

        var exclude = SourceSpentByCost(costs, source);
        if (source is null) return true;
        var subject = new ManaPaymentSubject(source, null,
            resolver.TryAutoSelectSources(actor, mana, out _, exclude));
        var chosen = await agent.ChooseManaSourcesForAsync(ctx, mana, subject, ct).ConfigureAwait(false);
        if (chosen.IsCancelled) return false;
        if (chosen.Sources.Count == 0
            && resolver.TryAutoSelectSources(actor, mana, out var auto, exclude))
        {
            chosen = auto;
        }
        if (exclude is not null && chosen.Sources.Any(s => ReferenceEquals(s, exclude))) return true;
        resolver.ProduceFor(actor, mana, chosen);
        return true;
    }
}
