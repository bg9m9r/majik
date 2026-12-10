namespace Majik.Core.Definitions;

/// <summary>
/// The objects an effect acts on, as the printed words say them: "this creature",
/// "target creature", "the chosen creature", "creatures you control". An effect
/// holds one; it never reaches for the game itself.
/// </summary>
public abstract partial record Affected : IDefinitionData
{
    private protected Affected() { }

    /// <summary>The objects, as the effect resolves. An illegal target at
    /// resolution is not among them (CR 608.2b).</summary>
    internal abstract IReadOnlyList<object> Resolve(EffectContext context);

    /// <summary>The links this reads (CR 607.2d).</summary>
    internal virtual IEnumerable<LinkDef> Links => [];
}
