using Majik.Core.Events;
using Majik.Core.Stack;
using Majik.Core.Targeting;

namespace Majik.Core.Domain.DomainEvents;

/// <summary>
/// CR 601.2c, 603.3d, 115.7 — objects and players became targets of a spell or
/// ability: as it was put on the stack (cast, activated, triggered, copied), or
/// when its targets were changed. Made only by
/// <see cref="Majik.Core.Stack.OntoTheStack"/>, once per object put on the
/// stack, so ward (CR 702.21a) and every "becomes the target of" trigger see the
/// same event whichever way the object got its targets (#5300).
/// </summary>
public class TargetsChosenEvent : GameEvent
{
    /// <summary>
    /// The stack object (spell or ability) that has targets.
    /// </summary>
    public IStackObject StackObject { get; }

    /// <summary>
    /// The targets that were chosen.
    /// </summary>
    public IReadOnlyList<ITarget> Targets { get; }

    // A repeated activation can share its ability object with an earlier stack entry.
    internal IStackObject TargetingEntry { get; }

    internal TargetsChosenEvent(IStackObject stackObject, IEnumerable<ITarget> targets, Guid? entryId = null)
        : base()
    {
        StackObject = stackObject ?? throw new ArgumentNullException(nameof(stackObject));
        TargetingEntry = entryId is { } id && stackObject is not Spells.ISpell
            ? new StackEntry(stackObject, id) : stackObject;
        Targets = targets?.ToList().AsReadOnly() ?? throw new ArgumentNullException(nameof(targets));
    }
}
