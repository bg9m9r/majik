using Majik.Core.Targeting;

namespace Majik.Core.Definitions;

internal static class DefinitionTargets
{
    /// <summary>A definition is data shared by every game: a target requirement is the
    /// structured battlefield selector of a read line, or the printed phrase read by the engine (<see cref="TargetSpec.Target"/>). One built from
    /// objects already chosen, or from a function, is bound to a game and is refused.</summary>
    public static void RefuseRuntimeBound(Seq<TargetSpec> targets)
    {
        foreach (var spec in targets)
        {
            if (spec.Filter is not ZoneSelector { Zone: Zones.ZoneType.Battlefield } && !spec.Filter.Equals(Selector.Described(spec.Description)))
                throw new ArgumentException(
                    $"Target requirement \"{spec.Description}\" holds a runtime-bound selector: a definition needs a battlefield filter or TargetSpec.Target.",
                    nameof(targets));
        }
    }
}
