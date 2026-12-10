namespace Majik.Core.Definitions;

public abstract partial record Affected
{
    /// <summary>"Target creature": the object chosen for target slot <see cref="Slot"/> (CR 115).</summary>
    public sealed record Target(int Slot) : Affected
    {
        // The target request checks its own restrictions on resolution (CR 608.2b).
        // A legal target of “target permanent” can still be a noncreature.
        internal override bool OnlyWhileACreature => false;

        internal override IReadOnlyList<object> Resolve(EffectContext context) =>
            context.Target(Slot) is { } chosen ? [chosen] : [];
    }
}
