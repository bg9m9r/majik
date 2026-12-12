namespace Majik.Core.Definitions;

/// <summary>CR 702.178. The printed object has the child ability only at max speed.</summary>
public sealed record MaxSpeedDef(FrameDef Ability) : FrameDef
{
    internal override IEnumerable<LinkDef> Reads => Ability.Reads;
    internal override void Materialize(FrameBuildContext context) => context.AtMaxSpeed(Ability);
}
