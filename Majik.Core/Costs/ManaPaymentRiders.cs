using Majik.Core.Abilities;
using Majik.Core.Mana;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.Costs;

/// <summary>
/// #4384 — CR 106.6: some mana also does something to the spell it is spent on
/// ("that spell can't be countered": Cavern of Souls, Delighted Halfling). A
/// payment for a spell uses and spends such mana whenever it can without a
/// price: when its ability costs nothing beyond tapping, so a rider that costs
/// life or an exert (Boseiju, Arena of Glory) stays the player's choice. There
/// is nothing to ask the player: the effect is only ever to their advantage.
/// This chooses which abilities and sources make mana; which floating units are
/// then spent is <see cref="ManaUnitSelection"/>'s choice.
/// </summary>
public sealed partial class ManaPaymentResolver
{
    /// <summary>Whether <paramref name="ability"/>'s mana affects the spell of
    /// <paramref name="spend"/> and costs nothing beyond tapping.</summary>
    private static bool GivesRider(IManaAbility ability, ManaSpendContext? spend) =>
        spend is { Spell: not null } s
        && ability is ManaAbility { ProvenanceReaction: not null } rider
        && IsFree(ability)
        && s.Permits(rider.SpendRestriction)
        && ManaProvenanceSlot.EffectAppliesTo(rider, s.Spell.Card);

    /// <summary>
    /// <paramref name="picked"/> changed so that each source with such mana
    /// makes it, as far as the cost can still be paid: source by source, in the
    /// order named, so a {C} pip only Cavern can pay keeps its {C} ability
    /// (CR 107.4c).
    /// </summary>
    private List<IManaAbility> PreferRiderAbilities(Player payer, ManaCost cost,
        IReadOnlyList<IReadOnlyList<IManaAbility>> optionsPerSource, ManaSpendContext? spend, List<IManaAbility> picked)
    {
        var options = optionsPerSource.ToList();
        for (var i = 0; i < options.Count; i++)
        {
            var riders = options[i].Where(a => GivesRider(a, spend)).ToList();
            if (riders.Count == 0) continue;
            var narrowed = options.ToList();
            narrowed[i] = riders;
            if (AssignAndCheck(payer, cost, narrowed, spend) is not { } withRider) continue;
            options = narrowed;
            picked = withRider;
        }
        return picked;
    }
}
