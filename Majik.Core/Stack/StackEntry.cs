using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;

namespace Majik.Core.Stack;

/// <summary>
/// CR 113.7 / 603.3 — one entry on the stack, as a target. The engine puts the
/// same ability object on the stack once per firing (or activation), and each
/// entry is its own object to the rules, with its own entry id
/// (<see cref="Stack.GetEntryIds"/>). An ability on the stack is offered as a
/// target in this form, one per entry, so "counter target triggered ability"
/// names exactly one firing and leaves the others (CR 701.5a).
/// <para>
/// A target reference only: it is never pushed or resolved. Its
/// <see cref="Id"/> is the entry id, the same id a client sees for that entry
/// on the stack.
/// </para>
/// </summary>
/// <param name="Object">The object on the stack.</param>
/// <param name="EntryId">The id of its entry.</param>
public sealed record StackEntry(IStackObject Object, Guid EntryId) : IStackObject
{
    /// <summary>The entry id.</summary>
    public Guid Id => EntryId;

    public Player Controller => Object.Controller;

    public DateTime Timestamp => Object.Timestamp;

    public bool IsResolving => Object.IsResolving;

    /// <summary>Not supported: a stack entry reference is a target, not an object put on the stack.</summary>
    public ValueTask ResolveAsync(IPlayerAgent? agent, GameContext? game, CancellationToken ct = default) =>
        throw new InvalidOperationException("A StackEntry is a target reference; the stack resolves its Object.");

    /// <summary>The object a target names: the object of a <see cref="StackEntry"/>, otherwise the target itself.</summary>
    public static object Unwrap(object target) => target is StackEntry e ? e.Object : target;

    /// <summary>CR 113.7, 400.7: the object the ability <paramref name="target"/> names came from, for this
    /// firing while it is on the stack. Null for a spell or an unnamed source.</summary>
    internal static ObjectRef? SourceObjectOf(object target) => Unwrap(target) switch
    {
        Abilities.TriggeredAbility triggered when target is StackEntry e => triggered.SourceObjectOf(e.EntryId),
        Abilities.TriggeredAbility triggered => triggered.SourceObject,
        Abilities.ActivatedAbility activated => activated.SourceObject,
        _ => null,
    };

    /// <summary>
    /// Whether <paramref name="candidate"/> (from a fresh candidate pool) is
    /// the target <paramref name="chosen"/>: the same object, the same entry,
    /// or an entry of a chosen bare object.
    /// </summary>
    public static bool SameTarget(object candidate, object chosen) =>
        ReferenceEquals(candidate, chosen)
        || (candidate is StackEntry c && (c.Equals(chosen) || ReferenceEquals(c.Object, chosen)));
}
