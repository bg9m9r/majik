namespace Majik.Core.Definitions;

public abstract partial record QuantityDef
{
    /// <summary>"X": the value announced for the ability (CR 107.3, 602.2b).</summary>
    public sealed record X : QuantityDef
    {
        internal override int Evaluate(EffectContext context) => context.X;
    }
}
