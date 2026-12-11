using Majik.Core.Abilities;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Spells;
using Majik.Core.Targeting;

namespace Majik.Core.Stack;

/// <summary>
/// The one way a spell or ability is put on the stack, and the one announcement
/// that objects and players become its targets (#5300).
/// <para>CR 601.2c — the objects and players chosen for a spell's targets each
/// become a target of it, and abilities that trigger when they do trigger then.
/// A triggered ability's targets are chosen the same way as it is put on the
/// stack (CR 603.3d), an activated ability's as it is activated (CR 602.2b), and
/// a copy is put on the stack with its targets, kept or chosen anew
/// (CR 707.10, 707.10c). So every object announces its targets once, as it is
/// put on the stack, through <see cref="Put"/>: ward (CR 702.21a), the "becomes
/// the target of" triggers (CR 603.2e) and valiant read that one
/// <see cref="TargetsChosenEvent"/>, whichever way the object got there.</para>
/// <para>CR 115.7 — a target changed while the object is on the stack becomes
/// a target of it then: <see cref="TargetsChanged"/>. CR 115.10a — only what the
/// object targets is announced, never what it only affects.</para>
/// <para><see cref="Stack.Push"/> is banned everywhere else (the counted ban,
/// <c>BannedApiFunnels.tsv</c>), and <c>BecomesTargetedGuardTests</c> fails on a
/// second maker of the event or a new writer of a stack object's targets.</para>
/// </summary>
internal static class OntoTheStack
{
    /// <summary>
    /// Put <paramref name="stackObject"/> on <paramref name="stack"/> with the
    /// targets it holds: a triggered ability (CR 603.3) or a copy (CR 707.10),
    /// which is announced as nothing else.
    /// </summary>
    internal static StackActivation CopyActivation(Stack stack, StackActivation original, Players.Player controller, IEventBus? events)
    {
        if (!stack.GetAll().Contains(original))
            throw new InvalidOperationException("Only an activated ability on the stack can be copied.");
        return PutActivationCopy(stack, original.CopyOnStack(controller), events);
    }

    /// <summary>CR 707.10c — the copying instruction allows changing a target. The copy gets
    /// the chosen targets before it is announced, keeping the original object identities elsewhere.</summary>
    internal static StackActivation CopyActivation(Stack stack, StackActivation original, Players.Player controller,
        IEventBus? events, Game.GameContext game, int slot, int index, object newTarget)
    {
        if (!stack.GetAll().Contains(original))
            throw new InvalidOperationException("Only an activated ability on the stack can be copied.");
        var copy = original.CopyOnStack(controller);
        copy.TryReplaceHeldTarget(slot, index, newTarget, game);
        return PutActivationCopy(stack, copy, events);
    }

    private static StackActivation PutActivationCopy(Stack stack, StackActivation copy, IEventBus? events)
    {
        Put(stack, copy, events, copy.ChosenTargets.Count > 0 ? copy.CurrentHeldTargets() : null);
        return copy;
    }

    /// <summary>CR 115.7 — redirect a position of an activation already on the stack.</summary>
    internal static bool TryRedirectActivation(Stack stack, StackActivation activation, IEventBus? events,
        Game.GameContext game, int slot, int index, object newTarget)
    {
        var entry = stack.GetAll().Zip(stack.GetEntryIds()).LastOrDefault(pair => ReferenceEquals(pair.First, activation));
        if (entry.First is null) return false;
        var alreadyTargeted = activation.CurrentHeldTargets().Any(target => StackEntry.SameTarget(target, newTarget));
        if (!activation.TryReplaceHeldTarget(slot, index, newTarget, game)) return false;
        if (!alreadyTargeted) TargetsChanged(events, activation, [newTarget], entry.Second);
        return true;
    }

    internal static void Put(Stack stack, IStackObject stackObject, IEventBus? events) =>
        Put(stack, stackObject, events, targetsForAnnouncement: null);

    private static void Put(Stack stack, IStackObject stackObject, IEventBus? events,
        IReadOnlyList<object>? targetsForAnnouncement)
    {
        ArgumentNullException.ThrowIfNull(stack);
        ArgumentNullException.ThrowIfNull(stackObject);
        stack.Push(stackObject);
        Announce(events, stackObject, targetsForAnnouncement ?? TargetsOf(stackObject), stack.TopEntryId);
    }

    /// <summary>
    /// <see cref="Put(Stack, IStackObject, IEventBus?)"/> for an object whose
    /// putting there is announced as <paramref name="asItIsPut"/> (a spell
    /// becoming cast, CR 601.2i; an ability becoming activated, CR 602.2b),
    /// published before its targets, as clients read them. Generic so the bus
    /// dispatches on the event's own type.
    /// </summary>
    internal static void Put<TEvent>(Stack stack, IStackObject stackObject, IEventBus? events, TEvent asItIsPut)
        where TEvent : GameEvent
    {
        ArgumentNullException.ThrowIfNull(stack);
        ArgumentNullException.ThrowIfNull(stackObject);
        ArgumentNullException.ThrowIfNull(asItIsPut);
        stack.Push(stackObject);
        var entryId = stack.TopEntryId;
        events?.Publish(asItIsPut);
        Announce(events, stackObject, TargetsOf(stackObject), entryId);
    }

    /// <summary>
    /// CR 115.7 — <paramref name="newTargets"/> became targets of
    /// <paramref name="stackObject"/>, which is already on the stack (a
    /// redirect). Only the new targets become targeted; the kept ones did when
    /// it was put there.
    /// </summary>
    internal static void TargetsChanged(IEventBus? events, IStackObject stackObject, IEnumerable<object> newTargets, Guid? entryId = null)
    {
        ArgumentNullException.ThrowIfNull(stackObject);
        ArgumentNullException.ThrowIfNull(newTargets);
        Announce(events, stackObject, newTargets.ToList(), entryId);
    }

    /// <summary>
    /// The targets <paramref name="stackObject"/> holds, in announcement order:
    /// a spell's per slot (CR 601.2c), an ability's per requirement
    /// (CR 602.2b, 603.3d). An activated ability built with its targets only as
    /// <see cref="ITarget"/>s announces those.
    /// </summary>
    internal static IReadOnlyList<object> TargetsOf(IStackObject stackObject) => stackObject switch
    {
        Spell spell => spell.ChosenTargets.ToList(),
        TriggeredAbility triggered => triggered.ChosenTargets.SelectMany(s => s).ToList(),
        ActivatedAbility { ChosenTargets.Count: > 0 } activated => activated.ChosenTargets.SelectMany(s => s).ToList(),
        ActivatedAbility activated => activated.Targets.OfType<Target>().Select(t => t.TargetObject).OfType<object>().ToList(),
        _ => Array.Empty<object>(),
    };

    // CR 601.2c — nothing becomes the target of an object that targets nothing.
    private static void Announce(IEventBus? events, IStackObject stackObject, IReadOnlyList<object> targets, Guid? entryId = null)
    {
        if (events is null || targets.Count == 0) return;
        var wrapped = targets.Select(Target.Wrap).OfType<ITarget>().ToList();
        if (wrapped.Count == 0) return;
        events.Publish(new TargetsChosenEvent(stackObject, wrapped, entryId));
    }
}
