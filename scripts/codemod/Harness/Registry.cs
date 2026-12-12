using Majik.Codemod.Rewrites;

namespace Majik.Codemod;

/// <summary>The rewrites there are. A new rewrite is a class in Rewrites/ and a line here.</summary>
public static class Registry
{
    public static IReadOnlyList<Rewrite> All { get; } =
    [
        new YouFromResolution(),
        new PermanentSource(),
        new LibraryAction(),
        new SelectBuiltBackFace(),
        new BulkZoneMoves(),
        new AwaitedDeparture(),
        new SimultaneousWrites(),
        new ZoneTriggerConditions(),
        new FilteredObjectCosts(),
    ];
}
