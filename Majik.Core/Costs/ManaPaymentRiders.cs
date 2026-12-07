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
/// </summary>
public sealed partial class ManaPaymentResolver
{
    /// <summary>Whether <paramref name="ability"/>'s mana affects the spell of
    /// <paramref name="spend"/> and costs nothing beyond tapping.</summary>
    private static bool GivesRider(IManaAbility ability, ManaSpendContext? spend) =>
        spend is { Spell: not null } s
        && ability is ManaAbility { ProvenanceReaction: not null } rider
        && IsFree(ability)
        && s.Permits(rider.SpendRestriction);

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

    /// <summary>
    /// CR 601.2h — the payer chooses which mana to spend: mana with an effect on
    /// <paramref name="spell"/> goes first. The pool counts by colour, so every
    /// other unit the cost does not need is set aside while it is paid.
    /// </summary>
    private static bool PayRiderManaFirst(Player payer, ManaCost cost, Spells.ISpell? spell)
    {
        var riders = spell is null
            ? Array.Empty<ManaProvenanceSlot>()
            : payer.ManaProvenance.Where(s => s.OnSpent is not null && s.CanSpendOn(spell)
                && ((s.Source as ManaAbility)?.ProvenanceAppliesTo?.Invoke(spell.Card) ?? true)).ToArray();
        if (riders.Length == 0) return payer.PayMana(cost);

        var aside = new int[6];
        SetAside(0, ManaColor.Colorless, p => p.Colorless);
        SetAside(1, ManaColor.White, p => p.White);
        SetAside(2, ManaColor.Blue, p => p.Blue);
        SetAside(3, ManaColor.Black, p => p.Black);
        SetAside(4, ManaColor.Red, p => p.Red);
        SetAside(5, ManaColor.Green, p => p.Green);
        var paid = payer.PayMana(cost);
        payer.RestoreColoredMana(aside[1], aside[2], aside[3], aside[4], aside[5], colorless: aside[0]);
        return paid;

        void SetAside(int index, ManaColor color, Func<ManaPool, int> count)
        {
            var keep = riders.Count(s => s.Color == color);
            var one = new int[6];
            one[index] = 1;
            while (count(payer.ManaPool) > keep
                && payer.ManaPool.RemoveColored(one[1], one[2], one[3], one[4], one[5], colorless: one[0]).CanPay(cost))
            {
                payer.WithholdColoredMana(one[1], one[2], one[3], one[4], one[5], colorless: one[0]);
                aside[index]++;
            }
        }
    }
}
