namespace Majik.Core.Definitions;

public abstract partial record Affected
{
    /// <summary>"Target creature": the object chosen for target slot <see cref="Slot"/> (CR 115).</summary>
    public sealed record Target(int Slot) : Affected
    {
        internal override IReadOnlyList<object> Resolve(EffectContext context) =>
            context.Target(Slot) is { } chosen ? [chosen] : [];
    }
}
