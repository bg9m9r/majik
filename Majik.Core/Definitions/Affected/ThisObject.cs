namespace Majik.Core.Definitions;

public abstract partial record Affected
{
    /// <summary>"This creature": the source, only while it is the same object on the
    /// battlefield (CR 400.7). Last-known information is for reading, never for being
    /// affected.</summary>
    public sealed record ThisObject(string? PrintedReference = null) : Affected
    {
        internal override bool OnlyWhileACreature => false;

        internal override IReadOnlyList<object> Resolve(EffectContext context) =>
            context.Source is { Zone: Zones.ZoneType.Battlefield } source && !context.SourceHasLeft
                ? [source]
                : [];
    }
}
