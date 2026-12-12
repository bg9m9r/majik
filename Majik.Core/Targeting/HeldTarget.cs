using System.Collections;
using Majik.Core.Cards;
using Majik.Core.Stack;

namespace Majik.Core.Targeting;

/// <summary>
/// CR 115.1 / 400.7 / 608.2b — one target of a spell or ability on the stack,
/// held as the object it was when it became the target. What a spell or ability
/// keeps of a target is this, never a bare card:
/// <list type="bullet">
///   <item>a card (a permanent, a card in a graveyard or in exile) is named by
///   its <see cref="ObjectRef"/>. Once the card has changed zones it is a new
///   object, and the target is gone for good, even if the card is back where it
///   was (CR 400.7);</item>
///   <item>a spell or ability on the stack is named by its stack object
///   (<see cref="StackObject"/>), never by its card: a copy of a spell shares
///   the original's card (CR 707.10) and is another object;</item>
///   <item>a player is the player.</item>
/// </list>
/// <para><see cref="Current"/> is the one answer to "is this still the object
/// that was targeted", for every spell and every activated and triggered
/// ability, with no opt-in. In a game it is
/// <see cref="Majik.Core.Game.Game.TryGet(ObjectRef)"/>, so a face-down
/// permanent turned face up, which is the same object under another card
/// (CR 708.8), is still the target and the card now standing for it is what
/// the effects are handed. A card built outside any game (a legacy test's) is
/// judged by the same rule without the search (<see cref="TrackedObject"/>).</para>
/// </summary>
public sealed class HeldTarget
{
    private readonly TrackedObject? _object;

    private HeldTarget(object chosen, TrackedObject? tracked)
    {
        Chosen = chosen;
        _object = tracked;
    }

    /// <summary><paramref name="chosen"/> becomes a target now: it is held as
    /// the object it is at this moment.</summary>
    public static HeldTarget Take(object chosen)
    {
        ArgumentNullException.ThrowIfNull(chosen);
        return new HeldTarget(chosen, TrackedObject.Of(chosen as ICard));
    }

    /// <summary>What was chosen: the card, the player, the spell or the
    /// <see cref="StackEntry"/>.</summary>
    public object Chosen { get; }

    /// <summary>For a card: the object it was when it became the target.</summary>
    public ObjectRef? Object => _object?.Ref;

    /// <summary>For a spell or ability on the stack: the id of that stack
    /// object (an ability's is its entry's, <see cref="StackEntry.EntryId"/>).
    /// A copy of a spell has its own (CR 707.10).</summary>
    public Guid? StackObject => Chosen switch
    {
        IStackObject onTheStack => onTheStack.Id,
        UnmappedStackOperand missing => missing.StackObject,
        _ => null,
    };

    /// <summary>
    /// The target as it is now, while it is still the object that was chosen;
    /// null once it is not (CR 400.7). For a card this is the card that is that
    /// object now, which after a face-down permanent was turned face up is
    /// another card than <see cref="Chosen"/> (CR 708.8). A player, and a spell
    /// or ability, is itself: whether it is still on the stack is its
    /// requirement's question, not this one.
    /// </summary>
    public object? Current
    {
        get
        {
            if (_object is null) return Chosen;
            var card = _object.Card;
            return (card.Owner ?? card.Controller)?.Game is { } game
                ? game.TryGet(_object.Ref)
                : _object.Current;
        }
    }

    internal bool Names(object candidate) =>
        Object is { } held && candidate is ICard card
            ? TrackedObject.Of(card)?.Ref == held
            : StackEntry.SameTarget(candidate, Chosen) || StackEntry.SameTarget(Chosen, candidate);

    /// <summary>This target in a simulated copy of the game: the copy's object
    /// for what was chosen, the same object there (<see cref="ObjectRef"/>
    /// survives the copy).</summary>
    internal HeldTarget CopyFor(Func<object, object> copyOf)
    {
        var copied = copyOf(Chosen);
        return new HeldTarget(copied, _object is not null && copied is Card card ? _object.CopyFor(_ => card) : null);
    }
}

// An inspection-only fork keeps the identity of an unavailable stack target (CR 115.1).
internal sealed record UnmappedStackOperand(Guid? StackObject);

/// <summary>
/// The targets of an activated or triggered ability (CR 602.2b, 603.3d), one
/// list per target requirement, each held as the object it was when it was
/// chosen (<see cref="HeldTarget"/>). Fixed once taken: an ability's targets
/// are chosen anew each time it is put on the stack.
/// </summary>
public sealed class HeldTargets
{
    private readonly IReadOnlyList<IReadOnlyList<HeldTarget>> _slots;

    private HeldTargets(IReadOnlyList<IReadOnlyList<object>> chosen)
    {
        Chosen = chosen;
        _slots = chosen.Select(slot =>
            (IReadOnlyList<HeldTarget>)(slot ?? []).Where(t => t is not null).Select(HeldTarget.Take).ToArray()).ToArray();
    }

    internal HeldTargets(IReadOnlyList<IReadOnlyList<HeldTarget>> slots)
    {
        _slots = slots;
        Chosen = slots.Select(slot => (IReadOnlyList<object>)slot.Select(t => t.Chosen).ToArray()).ToArray();
    }

    /// <summary>No target chosen.</summary>
    public static HeldTargets None { get; } = new(Array.Empty<IReadOnlyList<object>>());

    /// <summary><paramref name="chosen"/> become the targets now.</summary>
    public static HeldTargets Take(IReadOnlyList<IReadOnlyList<object>>? chosen) =>
        chosen is null or { Count: 0 } ? None : new HeldTargets(chosen);

    /// <summary>What was chosen, per requirement, as it was given.</summary>
    public IReadOnlyList<IReadOnlyList<object>> Chosen { get; }

    /// <summary>The targets, per requirement.</summary>
    public IReadOnlyList<IReadOnlyList<HeldTarget>> Slots => _slots;

    /// <summary>The objects the card targets were when chosen.</summary>
    public IEnumerable<ObjectRef> Objects =>
        _slots.SelectMany(slot => slot).Select(t => t.Object).OfType<ObjectRef>();
}

/// <summary>
/// The current targets of a spell (CR 601.2c, 115.7), in announcement order,
/// each held as the object it was when it became the spell's target
/// (<see cref="HeldTarget"/>). A list of what was chosen to its readers; every
/// write takes the target as the object it is at that moment, so no target of
/// a spell is without its object, however the spell was built.
/// </summary>
public sealed class HeldTargetList : IList<object>
{
    private readonly List<HeldTarget> _held = [];

    /// <summary>The target at <paramref name="index"/>.</summary>
    public HeldTarget Held(int index) => _held[index];

    /// <summary>The targets, in order.</summary>
    public IReadOnlyList<HeldTarget> AllHeld => _held;

    /// <summary>The objects the card targets were when they became targets.</summary>
    public IEnumerable<ObjectRef> Objects => _held.Select(t => t.Object).OfType<ObjectRef>();

    /// <summary>Replace the targets with <paramref name="held"/>, each kept as
    /// the object it already names (a copy has its original's targets,
    /// CR 707.10).</summary>
    internal void ReplaceWith(IEnumerable<HeldTarget> held)
    {
        var kept = held.ToList();
        _held.Clear();
        _held.AddRange(kept);
    }

    public object this[int index]
    {
        get => _held[index].Chosen;
        set => _held[index] = HeldTarget.Take(value);
    }

    public int Count => _held.Count;
    public bool IsReadOnly => false;
    public void Add(object item) => _held.Add(HeldTarget.Take(item));
    public void Insert(int index, object item) => _held.Insert(index, HeldTarget.Take(item));
    public void Clear() => _held.Clear();
    public bool Contains(object item) => IndexOf(item) >= 0;
    public int IndexOf(object item) => _held.FindIndex(t => Equals(t.Chosen, item));
    public void RemoveAt(int index) => _held.RemoveAt(index);

    public bool Remove(object item)
    {
        var at = IndexOf(item);
        if (at < 0) return false;
        _held.RemoveAt(at);
        return true;
    }

    public void CopyTo(object[] array, int arrayIndex)
    {
        foreach (var target in _held) array[arrayIndex++] = target.Chosen;
    }

    public IEnumerator<object> GetEnumerator() => _held.Select(t => t.Chosen).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
