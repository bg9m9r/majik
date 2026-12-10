using Majik.Core.Costs;

namespace Majik.Core.Definitions;

/// <summary>
/// One cost of an activated ability, as the printed words say it: each
/// comma-separated part of a cost is a node (CR 602.1, 118). For a cost the rule
/// fixes the zone (you sacrifice permanents you control, CR 701.21a; you discard
/// from your hand), so a cost filters with an <see cref="Targeting.ObjectFilter"/>
/// and never a selector.
/// </summary>
public abstract partial record CostDef : IDefinitionData
{
    private protected CostDef() { }

    /// <summary>The cost the engine pays for this node, bound to the ability's source.</summary>
    internal abstract ICost Bind(CostContext context);
}
