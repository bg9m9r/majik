using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Targeting;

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

    /// <summary>Restore inherent rules triggers to the running copy's stack without announcing them again.</summary>
    internal void CarryRulesTriggersFrom(Stack live, Func<TriggeredAbility, TriggeredAbility> rebind)
    {
        foreach (var (entry, id) in live.GetAll().Zip(live.GetEntryIds()))
        {
            if (entry is not TriggeredAbility { Condition: ICopiableRulesTrigger } trigger) continue;
            _objects.Push(rebind(trigger));
            _entryIds.Push(id);
        }
    }

    /// <summary>
    /// Simulation-only: build a new Stack whose objects are remapped clones of
    /// the objects in <paramref name="src"/>, using <paramref name="cardMap"/>
    /// (InstanceId → cloned ICard) and <paramref name="playerMap"/> (original
    /// Player → cloned Player) to redirect source-card and target references.
    ///
    /// Spells retain their identity, targets and announced X. Inherent rules triggers
    /// are rebound with their firing. Other abilities and spell effects are omitted (#5533).
    ///
    /// The spells keep their relative stack order.
    /// </summary>
    internal static Stack CloneFrom(
        Stack src,
        IReadOnlyDictionary<Guid, ICard> cardMap,
        IReadOnlyDictionary<Player, Player> playerMap,
        Func<object, object> rebind)
    {
        ArgumentNullException.ThrowIfNull(rebind);
        var clone = new Stack(eventBus: null);   // sim stack — no event bus
        // #4757 — nothing of the copied game is carried into the copy. A card
        // in no zone (a copied spell's, CR 707.10) is the copy's own object
        // for it, and so is whatever else a spell targets that is not copied
        // here (an ability on the stack).
        ICard Copied(ICard card) =>
            cardMap.TryGetValue(card.InstanceId, out var mapped) ? mapped : (ICard)rebind(card);
        object Own(object live) => rebind(live);
        // The copied spell for each spell below, for a spell that targets one.
        var spells = new Dictionary<object, object>(ReferenceEqualityComparer.Instance);

        // GetAll() returns bottom-to-top; push in that order so the original
        // bottom ends up at the bottom and the original top ends up on top.
        foreach (var (obj, entryId) in src.GetAll().Zip(src.GetEntryIds()))
        {
            if (obj is TriggeredAbility { Condition: ICopiableRulesTrigger } trigger)
            {
                clone._objects.Push((TriggeredAbility)rebind(trigger));
                clone._entryIds.Push(entryId);
                continue;
            }
            if (obj is not Majik.Core.Spells.Spell spell)
            {
                // Activated/triggered abilities carry captured closures over
                // original game objects — cannot be safely remapped.
                // Skip silently (documented on this method).
                continue;
            }

            // Remap source card: look up the clone by InstanceId.
            var clonedCard = Copied(spell.Card);

            // Remap controller.
            var clonedController = playerMap.TryGetValue(spell.Controller, out var cp)
                ? cp
                : spell.Controller;

            // Remap targets: for each ITarget, rebuild a new Target pointing
            // at the cloned object: a player, a permanent, a card, a spell
            // below this one. A spell targeting an omitted ability has an
            // illegal target in the copy.
            var remappedTargets = spell.Targets
                .Select(t => RemapTarget(t, Copied, playerMap, spells, Own))
                .ToList();

            var clonedSpell = new Majik.Core.Spells.Spell(
                card: clonedCard,
                controller: clonedController,
                targets: remappedTargets)
            {
                ChosenX = spell.ChosenX,
                PaidObjects = spell.PaidObjects,
                CopiedManaValueBasis = spell.CopiedManaValueBasis,
            };

            clonedSpell.SourceObject = spell.SourceObject;

            // Preserve the original Spell.Id so snapshot equality holds:
            // the stack DTO emits spell.Id as the stack-object key.
            clonedSpell.Id = spell.Id;

            // Copy boolean stamps (each defaults to false on a fresh Spell, so
            // only set when the original had it set).
            if (spell.WasFreeCast)         clonedSpell.WasFreeCast         = true;
            if (spell.WasCastForEscape)    clonedSpell.WasCastForEscape    = true;
            if (spell.WasCastFromSuspend)  clonedSpell.WasCastFromSuspend  = true;
            if (spell.WasCastFromHand)     clonedSpell.WasCastFromHand     = true;
            if (spell.WasCastFromLibrary)  clonedSpell.WasCastFromLibrary  = true;
            if (spell.WasCastFromGraveyard) clonedSpell.WasCastFromGraveyard = true;
            if (spell.WasKicked)           clonedSpell.WasKicked           = true;
            if (spell.CannotBeCountered)   clonedSpell.CannotBeCountered   = true;
            if (spell.IsCopy)              clonedSpell.IsCopy              = true;
            clonedSpell.TimesKicked = spell.TimesKicked;
            clonedSpell.TotalManaSpentThisCast = spell.TotalManaSpentThisCast;
            if (spell.PostResolutionZoneOverride.HasValue)
                clonedSpell.PostResolutionZoneOverride = spell.PostResolutionZoneOverride;
            if (spell.GiftRecipient != null && playerMap.TryGetValue(spell.GiftRecipient, out var gr))
                clonedSpell.GiftRecipient = gr;

            // Remap raw ChosenTargets (flat list of objects used by resolution),
            // each as the object the live spell holds (CR 400.7): a target that
            // is gone in the live game is gone in the copy.
            spell.CopyTargetsInto(clonedSpell, raw => RemapRawTarget(raw, Copied, playerMap, spells, Own));

            spells[spell] = clonedSpell;
            clone._objects.Push(clonedSpell);
            clone._entryIds.Push(clonedSpell.Id);
        }

        // _objects was pushed bottom-to-top, giving us top-to-bottom internal
        // order (System.Stack is LIFO).  But we pushed in GetAll() order which
        // is bottom-to-top, so the last push was the original top — which is
        // now Peek()/Top of the clone.  Correct.
        return clone;
    }

    private static ITarget RemapTarget(
        ITarget t,
        Func<ICard, ICard> copied,
        IReadOnlyDictionary<Player, Player> playerMap,
        Dictionary<object, object> spells,
        Func<object, object> own)
    {
        if (t is not Target concreteTarget) return (ITarget)own(t);

        return concreteTarget.TargetType switch
        {
            TargetType.Player when concreteTarget.GetPlayer() is { } origPlayer =>
                playerMap.TryGetValue(origPlayer, out var clonePlayer)
                    ? Target.Player(clonePlayer)
                    : t,

            TargetType.Permanent when concreteTarget.GetPermanent() is { } origPerm =>
                copied(origPerm) is Majik.Core.Cards.Permanent clonePerm
                    ? Target.Permanent(clonePerm)
                    : t,

            TargetType.Card when concreteTarget.GetCard() is { } origCard =>
                Target.Card(copied(origCard)),

            // A spell below this one on the stack: the copy's spell.
            TargetType.Spell when concreteTarget.GetSpell() is { } origSpell
                && spells.TryGetValue(origSpell, out var cloneSpell) =>
                Target.Spell((Majik.Core.Spells.ISpell)cloneSpell),

            // An ability (see CloneFrom), or anything else: the copy's own.
            _ => (ITarget)own(t)
        };
    }

    private static object RemapRawTarget(
        object raw,
        Func<ICard, ICard> copied,
        IReadOnlyDictionary<Player, Player> playerMap,
        Dictionary<object, object> spells,
        Func<object, object> own)
    {
        if (raw is Player p && playerMap.TryGetValue(p, out var cp2)) return cp2;
        if (raw is Majik.Core.Cards.Card c) return copied(c);
        if (spells.TryGetValue(raw, out var spell)) return spell;
        return own(raw);
    }
}
