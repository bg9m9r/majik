namespace Majik.Core.Definitions;

public abstract partial record QuantityDef
{
    /// <summary>CR 702.179f. “Your speed” on a resolving effect.</summary>
    public sealed record Speed : QuantityDef
    {
        internal override int Evaluate(EffectContext context) => context.Controller.Speed;
    }
}
