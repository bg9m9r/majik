using System.Collections.Immutable;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Simulation;
using Majik.Core.Spells;
using Majik.Core.Targeting;
using Spell = Majik.Core.Spells.Spell;

namespace Majik.Core.Stack;

/// <summary>
/// Manages the spell/ability stack.
/// Implements LIFO (Last In, First Out) structure per Magic rules.
/// </summary>
public class Stack
{
    private readonly System.Collections.Generic.Stack<IStackObject> _objects = new();
    // Parallel to _objects: the id of each stack entry. Equals the object's Id,
    // except for a repeat push of an object already on the stack (one triggered
    // ability that fired twice, CR 603.3), which gets a StackEntryIds.Repeat id.
    private readonly System.Collections.Generic.Stack<Guid> _entryIds = new();
    private readonly List<CastInProgress> _beingCast = new();

    /// <summary>
    /// CR 601.2a — spells being cast: moved to the stack, not yet pushed
    /// (see <see cref="CastInProgress"/>), oldest first. Display data for
    /// snapshots only; not part of <see cref="GetAll"/>.
    /// </summary>
    public IReadOnlyList<CastInProgress> BeingCast => _beingCast.ToArray();

    internal CastInProgress BeginCast(ICard card, Player caster, Guid id, Costs.IAlternativeCost? alternative = null)
    {
        var cast = new CastInProgress(card, caster, id, alternative);
        _beingCast.Add(cast);
        return cast;
    }

    internal CastInProgress? FindCast(ICard card) =>
        _beingCast.LastOrDefault(c => ReferenceEquals(c.Card, card));

    internal void EndCast(ICard card) => _beingCast.RemoveAll(c => ReferenceEquals(c.Card, card));
    private readonly IEventBus? _eventBus;

    /// <summary>
    /// Whether the stack is empty.
    /// </summary>
    public bool IsEmpty => _objects.Count == 0;

    /// <summary>
    /// Number of objects on the stack.
    /// </summary>
    public int Count => _objects.Count;

    /// <summary>
    /// The top object on the stack (most recently added).
    /// </summary>
    public IStackObject? Top => _objects.Count > 0 ? _objects.Peek() : null;

    public Stack(IEventBus? eventBus = null)
    {
        _eventBus = eventBus;
    }

    /// <summary>
    /// The controller of the stack object that is CURRENTLY resolving, set by
    /// the resolution entry points (<see cref="Majik.Core.Services.StackResolver"/>,
    /// <see cref="Majik.Core.Abilities.TriggeredAbility.ResolveAsync"/>,
    /// <see cref="Majik.Core.Abilities.ActivatedAbility.ResolveAsync"/>) for the
    /// duration of that object's resolution. Read by
    /// <see cref="PublishSpellCountered"/> so a "counter" effect run during
    /// resolution can attribute the counter to "a spell or ability you
    /// control" (Baral, Chief of Compliance) without every counter caller
    /// having to thread the countering controller explicitly. Null when no
    /// object is mid-resolution.
    /// </summary>
    public Player? CurrentResolutionController { get; set; }

    /// <summary>
    /// The game's zone service, when the stack belongs to one. A spell's card
    /// leaving the stack moves through it (<see cref="Majik.Core.Spells.SpellStackExit"/>)
    /// so its zone lists, CardMovedEvent and zone-change replacements stay in
    /// step. Null for a bare test stack: the move then only updates the lists.
    /// </summary>
    public Majik.Core.Services.ZoneService? ZoneService { get; internal set; }

    /// <summary>
    /// The stack object StackResolver is resolving right now, and the stack
    /// entry id it had. Null when nothing is mid-resolution through the
    /// resolver. Read by <see cref="PublishSpellCountered"/> to name what
    /// countered a spell (SpellCounteredEvent.CounteringObject).
    /// </summary>
    public IStackObject? CurrentlyResolving { get; internal set; }

    /// <inheritdoc cref="CurrentlyResolving"/>
    public Guid? CurrentlyResolvingEntryId { get; internal set; }

    /// <summary>
    /// CR 701.5 — announce that <paramref name="spell"/> was countered. Fires
    /// <see cref="Majik.Core.Domain.DomainEvents.SpellCounteredEvent"/> on the
    /// stack's event bus, attributing the counter to
    /// <see cref="CurrentResolutionController"/> (the controller of the
    /// spell/ability that is resolving and performed the counter). Called from
    /// the single counter chokepoint
    /// (<see cref="Majik.Core.CardData.OracleSpellBinder.RemoveFromStack"/>).
    /// </summary>
    internal void PublishSpellCountered(Majik.Core.Spells.ISpell spell)
    {
        if (spell is null) return;
        _eventBus?.Publish(
            new Majik.Core.Domain.DomainEvents.SpellCounteredEvent(
                spell, CurrentResolutionController)
            {
                CounteringObject = CurrentlyResolving,
                CounteringEntryId = CurrentlyResolving is null ? null : CurrentlyResolvingEntryId,
            });
    }

    /// <summary>
    /// Add an object to the top of the stack.
    /// </summary>
    public void Push(IStackObject stackObject)
    {
        if (stackObject == null)
        {
            throw new ArgumentNullException(nameof(stackObject));
        }
        if (stackObject is StackEntry)
        {
            throw new ArgumentException("A StackEntry is a target reference; push its Object.", nameof(stackObject));
        }

        var entryId = NextEntryId(stackObject);
        _objects.Push(stackObject);
        _entryIds.Push(entryId);
        // CR 400.7 / 603.3 — a triggered ability's per-firing source stamp
        // follows its stack entry (TriggeredAbility.SourceObject).
        (stackObject as Majik.Core.Abilities.TriggeredAbility)?.OnPutOnStack(entryId);
        NameSourceObject(stackObject);
        _eventBus?.Publish(new StackObjectAddedEvent(stackObject) { EntryId = entryId });
    }

    // CR 112.1 / 113.7a — the object a spell is, and the permanent an ability
    // that was not named when it was activated (a loyalty ability) comes from.
    private static void NameSourceObject(IStackObject stackObject)
    {
        if (stackObject is Majik.Core.Spells.Spell { Card: Card { Zone: Zones.ZoneType.Stack } card } spell)
        {
            spell.SourceObject ??= card.Ref;
        }
        else if (stackObject is Majik.Core.Abilities.ActivatedAbility { Source: Card { Zone: Zones.ZoneType.Battlefield } source } ability)
        {
            ability.SourceObject ??= source.Ref;
            ability.SourceHistory ??= Layers.DurationHistory.Of(source);
        }
    }

    /// <summary>
    /// The entry id of the top of the stack (see <see cref="GetEntryIds"/>),
    /// or null when the stack is empty.
    /// </summary>
    public Guid? TopEntryId => _entryIds.Count > 0 ? _entryIds.Peek() : null;

    /// <summary>
    /// The id of each stack entry, BOTTOM to TOP, parallel to
    /// <see cref="GetAll"/>. CR 603.3 — each firing of a triggered ability is
    /// its own stack object: the engine pushes the same ability object once per
    /// firing, so a repeat copy gets a <see cref="StackEntryIds.Repeat"/> id
    /// (the same scheme the order-triggers prompt uses) instead of sharing the
    /// first copy's id. Every other entry's id is its object's
    /// <see cref="IStackObject.Id"/>. Identity only: resolution still reads the
    /// shared object.
    /// </summary>
    public IReadOnlyList<Guid> GetEntryIds() => _entryIds.ToArray().Reverse().ToList().AsReadOnly();

    private Guid NextEntryId(IStackObject stackObject)
    {
        var copies = 0;
        foreach (var o in _objects) if (ReferenceEquals(o, stackObject)) copies++;
        if (copies == 0) return stackObject.Id;
        var used = new HashSet<Guid>(_entryIds);
        var id = stackObject.Id;
        for (var salt = copies; used.Contains(id); salt++) id = StackEntryIds.Repeat(stackObject.Id, salt);
        return id;
    }

    /// <summary>
    /// Remove and return the top object from the stack.
    /// </summary>
    public IStackObject? Pop()
    {
        if (_objects.Count == 0)
        {
            return null;
        }

        var entryId = _entryIds.Pop();
        var top = _objects.Pop();
        (top as Majik.Core.Abilities.TriggeredAbility)?.OnTakenFromStack(entryId);
        return top;
    }

    /// <summary>
    /// Get all objects on the stack from BOTTOM to TOP: index 0 is the first
    /// object put on the stack, the last element is the top (the object that
    /// resolves next, CR 608.1). Returns a read-only list for encapsulation.
    /// </summary>
    public IReadOnlyList<IStackObject> GetAll()
    {
        // System.Collections.Generic.Stack.ToArray() is top-first; reversed = bottom-first.
        return _objects.ToArray().Reverse().ToList().AsReadOnly();
    }

    /// <summary>
    /// Each entry on the stack as a target, BOTTOM to TOP (CR 113.7, 603.3):
    /// a spell as itself (it is on the stack once), an ability as a
    /// <see cref="StackEntry"/> naming that one firing or activation.
    /// </summary>
    public IReadOnlyList<IStackObject> TargetableEntries() =>
        GetAll().Zip(GetEntryIds(), (o, id) => o is Majik.Core.Spells.ISpell ? o : new StackEntry(o, id))
            .ToList().AsReadOnly();

    /// <summary>
    /// Whether the target <paramref name="target"/> is on the stack: a
    /// <see cref="StackEntry"/> while that entry is, any other object while
    /// it has an entry.
    /// </summary>
    public bool Contains(IStackObject target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target is StackEntry e)
            return _objects.Zip(_entryIds).Any(p => p.Second == e.EntryId && ReferenceEquals(p.First, e.Object));
        return _objects.Any(o => ReferenceEquals(o, target));
    }

    /// <summary>
    /// CR 701.5a — remove ONE entry from the stack (a counter, or a spell
    /// returned to its owner's hand): the entry a <see cref="StackEntry"/>
    /// names, or the topmost entry of any other object. In place: every other
    /// entry keeps its position, its entry id and, for a triggered ability, its
    /// firing's source stamp (CR 400.7, #4120), so an ability on the stack more
    /// than once keeps its other firings (#4200). Nothing is re-pushed, so
    /// nothing is announced as put on the stack again. Returns whether an
    /// entry was removed.
    /// </summary>
    public bool Remove(IStackObject target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var objects = _objects.ToArray();   // top first
        var ids = _entryIds.ToArray();
        var at = -1;
        for (var i = 0; i < objects.Length && at < 0; i++)
        {
            var match = target is StackEntry e
                ? ids[i] == e.EntryId && ReferenceEquals(objects[i], e.Object)
                : ReferenceEquals(objects[i], target);
            if (match) at = i;
        }
        if (at < 0) return false;

        _objects.Clear();
        _entryIds.Clear();
        for (var i = objects.Length - 1; i >= 0; i--)
        {
            if (i == at)
            {
                (objects[i] as Majik.Core.Abilities.TriggeredAbility)?.ForgetStackEntry(ids[i]);
                continue;
            }
            _objects.Push(objects[i]);
            _entryIds.Push(ids[i]);
        }
        return true;
    }

    /// <summary>
    /// Clear all objects from the stack.
    /// </summary>
    public void Clear()
    {
        _objects.Clear();
        _entryIds.Clear();
        _eventBus?.Publish(new StackClearedEvent());
    }

    internal ImmutableArray<StackCopyIssue> CopyIssues { get; private set; } = [];

    private void Install(IStackObject entry, Guid id)
    {
        _objects.Push(entry);
        _entryIds.Push(id);
    }

    /// <summary>Restore inherent rules triggers to an implicit copy without announcing them again.</summary>
    internal void CarryRulesTriggersFrom(Stack live, Func<TriggeredAbility, TriggeredAbility> rebind)
    {
        if (live.IsEmpty) return;
        foreach (var (entry, id) in live.GetAll().Zip(live.GetEntryIds()))
            if (entry is TriggeredAbility { Condition: ICopiableRulesTrigger } trigger)
                Install(rebind(trigger), id);
    }

    /// <summary>Restore the selected stack into this game's stack, without any live actions.</summary>
    internal void RestoreFrom(Stack source, IReadOnlyDictionary<Guid, ICard> cards,
        IReadOnlyDictionary<Player, Player> players, SimRebinder rebinder)
    {
        if (!source.IsEmpty)
            RestoreEntriesFrom(source, cards, players, rebinder);
        else if (!source.CopyIssues.IsEmpty)
            CopyIssues = ImmutableArray.Create(source.CopyIssues.AsSpan());
    }

    private void RestoreEntriesFrom(Stack source, IReadOnlyDictionary<Guid, ICard> cards,
        IReadOnlyDictionary<Player, Player> players, SimRebinder rebinder)
    {
        var objects = source._objects.ToArray(); // top first
        var ids = source._entryIds.ToArray();
        var byObject = new Dictionary<IStackObject, IStackObject?>(objects.Length, ReferenceEqualityComparer.Instance);
        var byEntry = new Dictionary<Guid, IStackObject?>(objects.Length);
        for (int i = objects.Length - 1; i >= 0; i--)
        {
            var original = objects[i];
            if (!byObject.TryGetValue(original, out var shell))
            {
                shell = original switch
                {
                    Spell spell when players.TryGetValue(spell.Controller, out var controller)
                        && CopyCard(spell.Card) is { } card => RestoreSpell(spell, card, controller, players),
                    TriggeredAbility { Condition: ICopiableRulesTrigger } trigger
                        when players.ContainsKey(trigger.Controller)
                        && (trigger.Source is not Card sourceCard || CopyCard(sourceCard) is not null)
                        => (TriggeredAbility)rebinder.Rebind(trigger)!,
                    _ => null,
                };
                byObject.Add(original, shell);
            }
            byEntry.Add(ids[i], shell);
        }

        // A child keeps omissions that have no executable entry to enumerate.
        // Merge by ID so an inspectable shell contributes only one report.
        var prior = source.CopyIssues.IsEmpty ? null : source.CopyIssues.ToDictionary(issue => issue.EntryId);
        using var omissions = source.CopyIssues.Where(issue => !byEntry.ContainsKey(issue.EntryId)).GetEnumerator();
        bool hasOmission = omissions.MoveNext();
        ImmutableArray<StackCopyIssue>.Builder? issues = null;
        int ordinal = 0;
        for (int i = objects.Length - 1; i >= 0; i--, ordinal++)
        {
            while (hasOmission && omissions.Current.SourceOrdinal <= ordinal)
            {
                (issues ??= ImmutableArray.CreateBuilder<StackCopyIssue>()).Add(omissions.Current);
                hasOmission = omissions.MoveNext();
                ordinal++;
            }

            var original = objects[i];
            var id = ids[i];
            var shell = byEntry[id];
            var (kind, reasons) = ClassifyCopy(original, shell);
            if (prior is not null && prior.TryGetValue(id, out var inherited)) reasons |= inherited.Reasons;
            if (original is Spell spell && shell is Spell restored)
            {
                if (spell.GiftRecipient is not null && restored.GiftRecipient is null)
                    reasons |= StackCopyReason.UnmappedOperand;
                spell.CopyTargetsInto(restored, Remap, target => new Target(target.Id, target.TargetType,
                    target is Target { TargetObject: { } raw } ? Remap(raw) : Missing(null)));
            }
            if (shell is not null) Install(shell, id);
            if (reasons != StackCopyReason.None)
                (issues ??= ImmutableArray.CreateBuilder<StackCopyIssue>()).Add(new(ordinal, id, kind, reasons));

            object Missing(Guid? stackId)
            {
                reasons |= StackCopyReason.UnmappedOperand;
                return new UnmappedStackOperand(stackId);
            }

            object Remap(object raw) => raw switch
            {
                StackEntry entry => byEntry.TryGetValue(entry.EntryId, out var mapped) && mapped is not null
                    ? new StackEntry(mapped, entry.EntryId) : Missing(entry.EntryId),
                IStackObject onStack => byObject.TryGetValue(onStack, out var mapped) && mapped is not null
                    ? mapped : Missing(onStack.Id),
                Player player => players.TryGetValue(player, out var copy) ? copy : Missing(null),
                ICard card => CopyCard(card) is { } copy ? copy : Missing(null),
                UnmappedStackOperand missing => Missing(missing.StackObject),
                _ => Missing(null),
            };
        }
        while (hasOmission)
        {
            (issues ??= ImmutableArray.CreateBuilder<StackCopyIssue>()).Add(omissions.Current);
            hasOmission = omissions.MoveNext();
        }
        CopyIssues = issues?.ToImmutable() ?? [];

        // CR 400.7, 707.10: an operand can still name a card held in no zone.
        // Reuse the rebinder's own copy when it belongs to one of the selected seats.
        ICard? CopyCard(ICard card) => cards.TryGetValue(card.InstanceId, out var mapped) ? mapped
            : card is Card concrete
                && (concrete.Owner is null || players.ContainsKey(concrete.Owner))
                && (concrete.Controller is null || players.ContainsKey(concrete.Controller))
                ? rebinder.CopyOfACardInNoZone(concrete) : null;
    }

    private static (StackCopyKind Kind, StackCopyReason Reasons) ClassifyCopy(IStackObject original, IStackObject? shell) =>
        original switch
        {
            Spell => (StackCopyKind.Spell, StackCopyReason.MissingSpellProgram
                | (shell is null ? StackCopyReason.UnmappedOperand : StackCopyReason.None)),
            TriggeredAbility { Condition: ICopiableRulesTrigger } => (StackCopyKind.Trigger,
                shell is null ? StackCopyReason.UnmappedOperand : StackCopyReason.None),
            IActivatedAbility => (StackCopyKind.Activation, StackCopyReason.UnsupportedActivation),
            ITriggeredAbility => (StackCopyKind.Trigger, StackCopyReason.UnsupportedTrigger),
            ISpell => (StackCopyKind.Spell, StackCopyReason.UnsupportedType),
            _ => (StackCopyKind.Other, StackCopyReason.UnsupportedType),
        };

    private static Spell RestoreSpell(Spell original, ICard card, Player controller,
        IReadOnlyDictionary<Player, Player> players) =>
        new(card, controller, original.Id, original.Timestamp)
        {
            SourceObject = original.SourceObject,
            ChosenX = original.ChosenX,
            // The receipt is immutable LKI: its ObjectRefs designate the same incarnations
            // in the destination's object memory and its view contains only values (CR 608.2h).
            PaidObjects = original.PaidObjects,
            CopiedManaValueBasis = original.CopiedManaValueBasis,
            WasFreeCast = original.WasFreeCast,
            WasCastForEscape = original.WasCastForEscape,
            WasCastFromSuspend = original.WasCastFromSuspend,
            WasCastFromHand = original.WasCastFromHand,
            WasCastFromLibrary = original.WasCastFromLibrary,
            WasCastFromGraveyard = original.WasCastFromGraveyard,
            WasKicked = original.WasKicked,
            CannotBeCountered = original.CannotBeCountered,
            IsCopy = original.IsCopy,
            TimesKicked = original.TimesKicked,
            TotalManaSpentThisCast = original.TotalManaSpentThisCast,
            PostResolutionZoneOverride = original.PostResolutionZoneOverride,
            GiftRecipient = original.GiftRecipient is { } gift && players.TryGetValue(gift, out var recipient)
                ? recipient : null,
        };
}
