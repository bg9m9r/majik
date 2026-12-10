using Majik.Core.Costs;

namespace Majik.Core.Definitions;

public abstract partial record CostDef
{
    /// <summary>"{T}" (CR 602.5a): tap the source.</summary>
    public sealed record TapSelf : CostDef
    {
        internal override ICost Bind(CostContext context) => Primitives.Costs.TapSelf(context.Permanent);
    }
}
