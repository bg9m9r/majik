namespace Majik.Core.Definitions;

public abstract partial record QuantityDef
{
    /// <summary>A printed number ("+3", "-1", "0").</summary>
    public sealed record Fixed(int Value) : QuantityDef
    {
        internal override int Evaluate(EffectContext context) => Value;
    }
}
