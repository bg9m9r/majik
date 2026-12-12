namespace Majik.Core.Definitions;

public abstract partial record Affected
{
    /// <summary>All legal picks in one target slot (CR 608.2b), optionally joined to the source.
    /// Distributive records the printed "each" for rendering. The source remains a non-target.</summary>
    public sealed record Target(int Slot, bool Distributive = false, ThisObject? JoinedSource = null) : Affected
    {
        internal override bool OnlyWhileACreature => false;

        internal override IReadOnlyList<object> Resolve(EffectContext context)
        {
            var picks = context.Targets(Slot);
            if (!Distributive && picks.Count > 1) picks = [picks[0]];
            if (JoinedSource?.Resolve(context) is not [var source] || picks.Contains(source)) return picks;
            return [source, .. picks];
        }
    }
}
