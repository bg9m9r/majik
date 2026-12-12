using Majik.Core.Cards;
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
}
