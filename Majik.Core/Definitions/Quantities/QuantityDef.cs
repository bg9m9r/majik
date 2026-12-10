namespace Majik.Core.Definitions;

/// <summary>
/// A number an instruction fixes as it resolves (CR 608.2h): evaluated once, and
/// the result is a constant in the effect it creates. It is not
/// <see cref="Layers.Quantity"/>, which a static ability's effect re-reads in the
/// view on every pass (CR 604.3, 611.3a, 613). A number that is counted or read
/// from the game ("for each", "equal to") is never a leaf here: it is a later
/// <c>InView</c> leaf over the existing <see cref="Layers.Quantity"/> expression
/// evaluated once at resolution, so this hierarchy has no second counting
/// vocabulary.
/// </summary>
public abstract partial record QuantityDef : IDefinitionData
{
    private protected QuantityDef() { }

    /// <summary>The announced X (CR 107.3, 601.2b, 602.2b).</summary>
    public static QuantityDef AnnouncedX { get; } = new X();

    public static QuantityDef Of(int value) => new Fixed(value);

    /// <summary>The number as the instruction resolves.</summary>
    internal abstract int Evaluate(EffectContext context);
}
