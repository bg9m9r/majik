namespace Majik.Core.Cards;

/// <summary>
/// What a permanent must be to have an ability printed in a section of its card: a Class "is level N or
/// greater" (CR 716.2a), or a Case is solved (CR 719.3c). It also has none of them once it has lost its
/// printed abilities (CR 613.1f). Read where the abilities of a card are listed
/// (<see cref="Card.IsOnUpFace"/>), so the same test covers triggering, activating and every other read.
/// </summary>
internal readonly record struct SectionGate(int Level, bool Solved)
{
    internal static SectionGate AtLevel(int level) => new(level, false);

    internal static SectionGate WhileSolved { get; } = new(1, true);

    /// <summary>A class level bar and "To solve" ask for no level and no designation, only that the
    /// permanent still has its printed abilities.</summary>
    internal static SectionGate Printed { get; } = new(1, false);

    /// <param name="level">The permanent's level; 1 for one with none (CR 716.2d).</param>
    internal bool Holds(int level, bool solved) => level >= Level && (!Solved || solved);
}
