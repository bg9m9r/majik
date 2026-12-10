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

    /// <summary>Whether an object this picks is affected only while it is a creature: true for
    /// one picked as a creature ("target creature", whose target is illegal once it is not one,
    /// CR 608.2b; "creatures you control"). False for an object the words name ("this creature",
    /// "the chosen creature"): the effect modifies that object (CR 611.2c), and its power and
    /// toughness count whenever it is a creature this turn (CR 208.3).</summary>
    internal virtual bool OnlyWhileACreature => true;
}
