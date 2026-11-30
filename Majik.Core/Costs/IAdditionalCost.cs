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
