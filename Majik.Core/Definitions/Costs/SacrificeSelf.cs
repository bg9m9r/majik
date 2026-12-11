using Majik.Core.Costs;

namespace Majik.Core.Definitions;

public abstract partial record CostDef
{
    /// <summary>"Sacrifice this creature" (CR 701.21a).</summary>
    public sealed record SacrificeSelf(string? PrintedReference = null) : CostDef
    {
        internal override ICost Bind(CostContext context) => Primitives.Costs.SacrificeSelf(context.Permanent);
    }
}
