using Majik.Core.Targeting;

namespace Majik.Core.Definitions;

internal static class DefinitionTargets
{
    /// <summary>A definition is data shared by every game: a target requirement is the
    /// printed phrase read by the engine (<see cref="TargetSpec.Target"/>). One built from
    /// objects already chosen, or from a function, is bound to a game and is refused.</summary>
    public static void RefuseRuntimeBound(Seq<TargetSpec> targets)
    {
        foreach (var spec in targets)
        {
            if (!spec.Filter.Equals(Selector.Described(spec.Description)))
                throw new ArgumentException(
                    $"Target requirement \"{spec.Description}\" holds a runtime-bound selector: a definition holds the printed phrase (TargetSpec.Target).",
                    nameof(targets));
        }
    }
}
