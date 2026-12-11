namespace Majik.Core.Definitions;

public abstract partial record Affected
{
    /// <summary>"Target creature": the object chosen for target slot <see cref="Slot"/> (CR 115).</summary>
    public sealed record Target(int Slot) : Affected
    {
        // Targets are rechecked against their own type requirement (CR 608.2b).
        internal override bool OnlyWhileACreature => false;

        internal override IReadOnlyList<object> Resolve(EffectContext context) =>
            context.Target(Slot) is { } chosen ? [chosen] : [];
    }
}
