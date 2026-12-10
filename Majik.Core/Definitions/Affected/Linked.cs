using Majik.Core.Cards;

namespace Majik.Core.Definitions;

public abstract partial record Affected
{
    /// <summary>"The chosen creature": what a link of the source names (CR 607.2d).</summary>
    public sealed record Linked(LinkDef Link) : Affected
    {
        internal override IEnumerable<LinkDef> Links => [Link];

        internal override bool OnlyWhileACreature => false;

        internal override IReadOnlyList<object> Resolve(EffectContext context) =>
            Link.Read(context) is Permanent { Zone: Zones.ZoneType.Battlefield } chosen ? [chosen] : [];
    }
}
