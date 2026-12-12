using Majik.Core.Cards;
using Majik.Core.Players;
using Majik.Core.Primitives;

namespace Majik.Core.Costs;

/// <summary>The spell or ability whose cost is being paid (CR 118.1, 601.2h).</summary>
public abstract class CostWithSource
{
    internal ICard? CostSource { get; private set; }
    internal SacrificeCause Cause => new(CostSource, IsCost: true);

    internal static void Bind(object? cost, ICard? source)
    {
        if (cost is CostWithSource bound) bound.CostSource = source;
    }

    // The first eligibility check can run before the player picks a branch (CR 601.2b).
    internal static bool CanPayForSpell(IAdditionalCost cost, Player caster, ICard spell)
    {
        BindForCast(cost, caster, spell);
        return cost.CanPayToCast(caster, spell);
    }

    private static void BindForCast(IAdditionalCost cost, Player caster, ICard spell)
    {
        Bind(cost, spell);
        if (cost is IObjectSelectionCost selected) selected.Selection.Bind(caster, spell);
        if (cost is OneOfAdditionalCost choice)
            foreach (var option in choice.Options) BindForCast(option, caster, spell);
    }
}
