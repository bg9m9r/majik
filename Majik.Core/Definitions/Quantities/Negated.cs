namespace Majik.Core.Definitions;

public abstract partial record QuantityDef
{
    /// <summary>"-X": the number below it, negated.</summary>
    public sealed record Negated(QuantityDef Inner) : QuantityDef
    {
        internal override int Evaluate(EffectContext context) => -Inner.Evaluate(context);
    }
}
