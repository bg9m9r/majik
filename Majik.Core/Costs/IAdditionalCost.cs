using Majik.Core.Players;

namespace Majik.Core.Costs;

/// <summary>
/// CR 601.2f — additional cost on top of mana cost. Resolved at spell
/// announcement, before mana payment. Examples:
///   - "As an additional cost to cast this spell, sacrifice a creature."
///   - "As an additional cost to cast this spell, discard a card."
///
/// Implementations are responsible for both checking legality + paying
/// the cost. <see cref="Pay"/> returns true on success.
/// </summary>
public interface IAdditionalCost
{
    string Description { get; }
    bool CanPay(Player caster);
    bool Pay(Player caster);

    /// <summary>
    /// CR 601.2a, 601.2g — whether the cost can be paid when
    /// <paramref name="spell"/> is cast. The spell is on the stack by the time
    /// costs are paid, so a cost that reads the hand does not count it (a
    /// discard cost with only the spell in hand cannot be paid). Defaults to
    /// <see cref="CanPay"/>.
    /// </summary>
    bool CanPayToCast(Player caster, Majik.Core.Cards.ICard? spell) => CanPay(caster);
}

/// <summary>
/// CR 601.2f — the costs a cast's total is computed with before the cast
/// begins (the offer, the mana prompt): the cast's own (kicker, options) and
/// the definition's printed "or pay {N}" costs, whose mana joins the total
/// (<see cref="IAddsManaToTotalCost"/>). The cast itself merges the printed
/// costs on its own (SpellCastFlow).
/// </summary>
public static class PrintedCostMana
{
    public static IReadOnlyList<IAdditionalCost>? With(
        IReadOnlyList<IAdditionalCost>? cast, IReadOnlyList<IAdditionalCost>? printed)
    {
        var adds = printed?.OfType<IAddsManaToTotalCost>().Cast<IAdditionalCost>().ToList();
        if (adds is null || adds.Count == 0) return cast;
        return (cast ?? Array.Empty<IAdditionalCost>()).Concat(adds).ToList();
    }
}

/// <summary>The caster's hand as an additional cost sees it while
/// <c>spell</c> is being cast: without the spell itself (CR 601.2a).</summary>
public static class AdditionalCostHand
{
    public static IEnumerable<Majik.Core.Cards.ICard> Without(Player caster, Majik.Core.Cards.ICard? spell) =>
        caster.Zones.Hand.GetCards().Where(c => !ReferenceEquals(c, spell));
}

/// <summary>
/// CR 601.2f — an additional cost whose payment makes the spell cost less
/// ("This spell costs {2} less to cast for each card exiled this way": the
/// March cycle). The reduction is a cost reduction, so it is part of the single
/// calculation (<see cref="CostReduction.TotalCost"/>): taken off with the other
/// reductions, the generic part floored once, before a minimum (Trinisphere).
/// </summary>
public interface IReducesTotalCost : IAdditionalCost
{
    /// <summary>The generic mana the payment takes off the total.</summary>
    int ReductionAmount { get; }
}
