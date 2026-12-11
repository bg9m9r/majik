using Majik.Core.Cards;
using Majik.Core.Domain.ValueObjects;
using Majik.Core.Events;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Targeting;
using Majik.Core.Zones;

namespace Majik.Core.Abilities;

/// <summary>
/// Represents a triggered ability on the stack.
/// </summary>
public class TriggeredAbility : ITriggeredAbility, IHoldsObjects
{
    private static readonly IReadOnlySet<ZoneType> DefaultActiveZones =
        new HashSet<ZoneType> { ZoneType.Battlefield };

    private ResolutionState _resolutionState;
    private readonly List<ITarget> _targets = new();
    private readonly List<IEffect> _effects = new();

    // Deferred targeting (Rule 601.2c / Rule 603.3): target requests are
    // declared at construction time; chosen targets are stored after the
    // controller's agent responds at stack-entry time, each as the object it
    // is then (CR 400.7, HeldTarget).
    private HeldTargets _held = HeldTargets.None;

    // Deferred mode choice (CR 700.2d / CR 603.3): a modal trigger declares a
    // ModeRequest at construction time; the chosen mode index(es) are stored
    // after the controller's agent responds at stack-entry time (the
    // triggered-ability analogue of ChosenTargets / the activated-ability
    // ChosenX ledger). Null until the engine prompts; effects read it off the
    // resolution context (ResolutionContext.ChosenModes).
    private IReadOnlyList<int>? _chosenModes;

    // CR 601.2d / CR 119.4 — deferred divide-damage announcement for a
    // "deals N damage divided as you choose among …" TRIGGERED ability
    // (Inferno Titan's enters-or-attacks trigger, Fury's ETB). The spec is
    // declared at construction time (the triggered-ability analogue of the
    // spell path's SpellDefinition.DamageDivision); the chosen per-target
    // split is recorded after the controller's agent responds at stack-entry
    // time (Rule 603.3, right after ChosenTargets), then threaded into
    // ResolutionContext.DamageDivision at resolve time. Null until prompted
    // (or when the trigger deals no divided damage).
    private IReadOnlyList<Game.DamageAllocation>? _chosenDamageDivision;

    public Guid Id { get; private set; }

    /// <summary>The keyword ability whose trigger this is (CR 702.108 Prowess,
    /// 702.93 Undying, 702.74 Evoke), set by the keyword's builder, so the
    /// keyword binder never wires it twice (#3839). Null for other triggers.</summary>
    public string? KeywordName { get; set; }

    /// <summary>
    /// CR 603.3a — the controller of a triggered ability is the player who
    /// controlled its source when it triggered. For an ability of a permanent
    /// on the battlefield that is the permanent's controller at that moment
    /// (CR 108.4, 110.2: a stolen permanent's abilities are the thief's),
    /// stamped as it triggers and kept per firing like the source stamps
    /// (#4225); for an ability that looks back at its source leaving, the
    /// player who controlled it as it left (CR 603.10a, #5204). Before it
    /// triggers, and for a delayed trigger (CR 603.7d) or a source off the
    /// battlefield otherwise, the player it was built for.
    /// </summary>
    public Player Controller => ControllerWhenTriggered ?? SourceController() ?? _builtFor;

    private readonly Player _builtFor;

    /// <summary>#4225 — the source's controller when the current firing
    /// triggered (CR 603.3a). Null before the ability triggers, once the
    /// firing has resolved, and for an ability whose controller is fixed
    /// (<see cref="SourceController"/> gives none).</summary>
    public Player? ControllerWhenTriggered { get; private set; }

    /// <summary>
    /// #4225 — "you" for this ability right now: the controller of its source
    /// permanent while that permanent is on the battlefield (CR 108.4, 110.2),
    /// otherwise null. A delayed triggered ability is controlled by the player
    /// who controlled what created it (CR 603.7d), so it has none.
    /// </summary>
    public Player? SourceController() =>
        this is not DelayedTriggeredAbility
        && Source is Permanent { Zone: ZoneType.Battlefield, Controller: { } c } ? c : null;
    /// <summary>The one answer to "who is 'you' for this ability": its source
    /// permanent's controller while it is on the battlefield, else (an ability
    /// that looks back, CR 603.10a) the player who controlled the source as it
    /// last left the battlefield, whichever move it was in (#5248). Null for a
    /// delayed trigger and for a source that was never a permanent.</summary>
    internal Player? ControllerNow() => SourceController() ?? ControllerAsItLeft();

    private Player? ControllerAsItLeft() =>
        this is not DelayedTriggeredAbility
        && Source is Card { Zone: not ZoneType.Battlefield } card && ActiveZones.Contains(ZoneType.Battlefield)
            ? card.Memory?.LatestPermanent(card.Ref.CardId)?.Controller : null;

    // CR 707.7: the copy effect that supplied this set of linked abilities.
    internal Layers.Timestamp CopyEffect { get; set; }
    internal int? CopiedFlipFace { get; set; }

    public DateTime Timestamp { get; private set; }
    internal int? ReplayTriggerSlot { get; private set; }
    public object Source { get; }
    public IReadOnlyList<ITarget> Targets => _targets.AsReadOnly();
    public IReadOnlyList<IEffect> Effects => _effects.AsReadOnly();
    public bool IsResolving => _resolutionState.IsResolving;
    public ITriggerCondition Condition { get; }
    public Func<bool>? InterveningIf { get; private set; }

    // CR 603.4 — an intervening "if" that asks about its own firing.
    private readonly Func<TriggeredAbility, bool>? _interveningIfFor;

    // CR 603.3d — target requirements that depend on what the firing's event
    // named ("target planeswalker that player controls").
    private readonly Func<TriggeredAbility, IReadOnlyList<TargetRequest>>? _targetRequestsFor;

    public IReadOnlySet<ZoneType> ActiveZones { get; }

    /// <summary>
    /// CR 711.3 — a face/state predicate gating whether this trigger's ABILITY
    /// is currently present on the object. Distinct from
    /// <see cref="InterveningIf"/> (which is a CR 603.4 condition re-checked at
    /// trigger time AND on resolution for an ALREADY-present ability): a false
    /// <see cref="ActiveWhen"/> means the ability isn't on the object at all —
    /// it can't trigger. Used by transform DFCs to attach BOTH faces' triggered
    /// abilities while only the active face's set fires (no register/unregister
    /// churn across the day/night flip). Null ⇒ always active.
    /// </summary>
    public Func<bool>? ActiveWhen { get; }

    internal int? RoomDoorOrdinal { get; init; }

    /// <summary>True iff this trigger's ability is currently present on its
    /// object (its <see cref="ActiveWhen"/> face/state gate passes, or there is
    /// no gate). Reads the live face state each call — no caching.</summary>
    public bool IsActiveFace() => (ActiveWhen?.Invoke() ?? true)
        && (Source is not Card card || card.IsOnUpFace(this));

    /// <summary>
    /// Targeting requests that the controller's agent must satisfy when the
    /// ability is about to be placed on the stack (Rule 603.3).
    /// Empty when the ability needs no targets.
    /// </summary>
    public IReadOnlyList<TargetRequest> TargetRequests { get; private set; }

    /// <summary>
    /// The targets chosen by the controller's agent (parallel list-of-lists
    /// matching <see cref="TargetRequests"/>). Populated by
    /// <see cref="SetChosenTargets"/> before the ability is pushed onto the
    /// stack. Effects should read from here, not from the legacy
    /// <see cref="Targets"/> collection.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<object>> ChosenTargets
    {
        get
        {
            // #4130 — a resolving trigger reads only its own targets (CR 608.2b).
            if (Resolving.Value is { } r && !ReferenceEquals(r, this) && !ReferenceEquals(r._firingOf, this))
                CrossTargetReads.Add($"{NameOf(r.Source)} read {NameOf(Source)}'s targets");
            return _held.Chosen;
        }
    }

    /// <summary>
    /// #4130 — the triggered ability resolving on this async flow, so a read of
    /// another ability's <see cref="ChosenTargets"/> during resolution is seen.
    /// </summary>
    private static readonly AsyncLocal<TriggeredAbility?> Resolving = new();

    /// <summary>
    /// #4130 — every read, during a trigger's resolution, of a different
    /// ability's chosen targets ("&lt;resolving source&gt; read &lt;source&gt;'s
    /// targets"). A resolve body must use its own targets (its
    /// <see cref="ResolutionContext.ChosenTargets"/>): another ability's are
    /// stale or belong to a different object on the stack. The full-game gate
    /// asserts this stays empty.
    /// </summary>
    public static System.Collections.Concurrent.ConcurrentBag<string> CrossTargetReads { get; } = new();

    private static string NameOf(object source) => source is Cards.ICard c ? c.Name : source.GetType().Name;

    /// <summary>
    /// CR 700.2d / CR 601.2b — the "choose one (or more)" mode request this
    /// trigger carries, declared at construction time. Null for a non-modal
    /// trigger. When present, the engine prompts the controller's agent for the
    /// mode(s) at stack-entry time (Rule 603.3) and records the answer via
    /// <see cref="SetChosenModes"/> — the triggered-ability analogue of
    /// <see cref="TargetRequests"/> / the activated-ability
    /// <c>ChosenX</c> ledger.
    /// </summary>
    public ModeRequest? ModeRequest { get; }

    /// <summary>
    /// CR 603.5 / CR 117.x — the "you may" gate this trigger carries, declared
    /// at construction time. Null for a MANDATORY trigger ("whenever X, do Y").
    /// When present, the trigger is OPTIONAL ("whenever X, you may do Y"): at
    /// resolution (CR 603.5 — the choice to perform a "may" instruction is made
    /// as the ability resolves) the controller's agent is prompted yes/no via
    /// <see cref="IPlayerAgent.ChooseYesNoAsync(string,Cards.BotIntent,System.Threading.CancellationToken)"/>;
    /// on a NO the effects are skipped entirely (the ability resolves as a
    /// no-op). When no agent is available to prompt (the dispatcher / shape
    /// path) the action is auto-taken — behaviour-preserving for every "you may"
    /// trigger written before this gate shipped, all of which resolved
    /// mandatorily. The triggered-ability analogue of the binder-bound optional
    /// yes/no prompt (#2720) but for bespoke-factory triggers.
    /// </summary>
    public OptionalTriggerPrompt? OptionalPrompt { get; private set; }

    /// <summary>#4141 — make this trigger a "you may" (CR 603.5) when its
    /// factory did not: <see cref="Majik.Core.CardData.OptionalTriggerBinder"/>.
    /// A prompt the factory declared is kept.</summary>
    internal void MakeOptional(OptionalTriggerPrompt prompt) => OptionalPrompt ??= prompt;

    /// <summary>
    /// CR 603.12 — a reflexive trigger, fired by an action taken while another
    /// ability resolved (<see cref="ReflexiveTrigger"/>). It is removed rather
    /// than put on the stack when it needs a target and none can be chosen
    /// (CR 603.3d).
    /// </summary>
    public bool IsReflexive { get; init; }

    /// <summary>
    /// The mode index(es) chosen by the controller's agent for this modal
    /// trigger (CR 700.2d). Populated by <see cref="SetChosenModes"/> before
    /// the ability is pushed onto the stack; threaded into
    /// <see cref="ResolutionContext.ChosenModes"/> at resolve time. Null until
    /// the engine prompts (or when the trigger is non-modal). A modal effect
    /// body should read the chosen mode off the resolution context, falling
    /// back to a factory default only when the slot was never populated (the
    /// no-agent dispatcher posture).
    /// </summary>
    public IReadOnlyList<int>? ChosenModes => _chosenModes;
    internal ModalResolution? ModalPlay { get; set; }

    /// <summary>
    /// CR 601.2d / CR 119.4 — the "deals N damage divided as you choose among
    /// …" announcement this trigger carries, declared at construction time.
    /// Null for a trigger that deals no divided damage. When present, the
    /// engine prompts the controller's agent for the per-target split AFTER
    /// targets are chosen (Rule 603.3, in
    /// <see cref="TriggerManager.PutPendingTriggersOnStackAsync"/>) and records
    /// the answer via <see cref="SetChosenDamageDivision"/> — the
    /// triggered-ability analogue of the spell path's
    /// <see cref="SpellDefinition.DamageDivision"/>
    /// (<see cref="SpellCastFlow.DivideDamageAsync"/>).
    /// </summary>
    public DamageDivisionSpec? DamageDivision { get; }

    /// <summary>
    /// CR 601.2d — the per-target damage split chosen by the controller's agent
    /// for this trigger's <see cref="DamageDivision"/>. Populated by
    /// <see cref="SetChosenDamageDivision"/> before the ability is pushed onto
    /// the stack; threaded into <see cref="ResolutionContext.DamageDivision"/>
    /// at resolve time. Null until the engine prompts (or when the trigger is
    /// non-divided, or a null agent records nothing — the effect body then
    /// falls back to an even split). Each entry pairs a chosen target token
    /// (and its position in the divided slot) with the assigned amount.
    /// </summary>
    public IReadOnlyList<Game.DamageAllocation>? ChosenDamageDivision => _chosenDamageDivision;

    /// <summary>
    /// What this firing's trigger event named, kept per firing
    /// (<see cref="TriggerFiring"/>).
    /// </summary>
    internal TriggerFiring Firing { get; private set; }

    /// <summary>
    /// CR 603.3 — "that player": the player this firing's event named, stamped
    /// by the condition as it matches and read at resolution off
    /// <see cref="ResolutionContext.TriggeringPlayer"/>.
    /// </summary>
    public Player? TriggeringPlayer => Firing.Player;

    /// <summary>Stamp the triggering player (<see cref="TriggeringPlayer"/>).</summary>
    public void SetTriggeringPlayer(Player? player) => Firing = Firing with { Player = player };

    /// <summary>
    /// CR 603.3 — the "it" / "that creature" the trigger event named, read at
    /// resolution off <see cref="ResolutionContext.TriggeringObject"/>.
    /// </summary>
    public TriggeringObject? TriggeringObject => Firing.Object;

    /// <summary>Stamp the object the trigger event named (CR 603.3), as it
    /// currently is (CR 400.7).</summary>
    public void SetTriggeringObject(Cards.Card card) => SetTriggeringObject(card, card.Ref);

    /// <summary>Stamp an object of <paramref name="card"/> that the trigger event
    /// named and that may be gone already (the permanent that left).</summary>
    public void SetTriggeringObject(Cards.Card card, ObjectRef named) =>
        Firing = Firing with { Object = new TriggeringObject(card, named) };

    /// <summary>
    /// CR 603.2 / 119.9 / 608.2h — the "that much" / "that many" of the trigger
    /// event (the life gained or lost, the damage dealt), read at resolution
    /// off <see cref="ResolutionContext.TriggeringAmount"/>, so two events
    /// while the first firing waits each keep their own amount.
    /// </summary>
    public int? TriggeringAmount => Firing.Amount;

    /// <summary>Stamp the amount of the trigger event
    /// (<see cref="TriggeringAmount"/>).</summary>
    public void SetTriggeringAmount(int? amount) => Firing = Firing with { Amount = amount };

    /// <summary>CR 508.1b, 802.2a — the attack this firing triggered on
    /// ("whenever a creature attacks"), stamped by <see cref="IsTriggered"/>
    /// for every such ability; null for any other event. Read at resolution off
    /// <see cref="ResolutionContext.TriggeringAttack"/>.</summary>
    public TriggeringAttack? TriggeringAttack => Firing.Attack;

    /// <summary>
    /// CR 508.5, 802.2a — "defending player" for this firing: that of the attack
    /// it triggered on, else that of its source, the attacking creature the
    /// ability belongs to. A card asks this (or
    /// <see cref="ResolutionContext.DefendingPlayer"/> as it resolves) and keeps
    /// no defending player of its own: there is none for a whole combat.
    /// </summary>
    public Player? DefendingPlayer => Firing.Attack?.DefendingPlayer
        ?? (SourceObject is { } self ? Combat.CombatStatus.Of(Controller)?.DefendingPlayerOf(self) : null);

    internal void RestoreFiring(TriggerFiring earlier) => Firing = earlier;

    /// <summary>
    /// CR 603.10a / 113.7a — the object of the source card this firing is about:
    /// for an ability that looks back at its source leaving the battlefield the
    /// permanent that left, otherwise the object the source is as it triggers.
    /// Effects read it through <see cref="ResolutionContext.SourceView"/>, and
    /// an effect that acts for "this permanent" tells that object from a later
    /// one of the same card (flickered in response) with
    /// <see cref="ResolutionContext.SourceIsStillThatPermanent"/> (CR 400.7).
    /// Null when the source is not a card or the ability did not trigger (a
    /// unit test resolving it directly).
    /// <para>CR 603.3 — the engine puts the same ability object on the stack
    /// once per firing, so it is kept per firing: each firing's stamp waits in
    /// order until that firing is put on the stack, is then held for its stack
    /// entry, and is made current again as that entry is popped to resolve. A
    /// flickered source's old firing therefore still names the old object even
    /// after the new object's firing re-stamped the ability.</para>
    /// </summary>
    public ObjectRef? SourceObject { get; private set; }

    /// <summary>Set <see cref="SourceObject"/> for a firing on
    /// <paramref name="e"/> (null for a trigger no event matched), before the
    /// intervening "if" is asked.</summary>
    internal void NameSourceObject(GameEvent? e)
    {
        if (Source is not Card card)
        {
            SourceObject = null;
            return;
        }

        // CR 603.7 — a delayed ability is about the object that made it,
        // whatever its card has become since.
        if (SourceObjectWhenCreated is { } created)
        {
            SourceObject = created;
            return;
        }

        if (e is CardMovedEvent { FromZone: ZoneType.Battlefield } moved && moved.ToZone != ZoneType.Battlefield
            && ReferenceEquals(moved.Card, card))
        {
            SourceObject = moved.ObjectThatLeft ?? card.Ref;
            return;
        }

        var left = ActiveZones.Contains(ZoneType.Battlefield) && !ActiveZones.Contains(card.Zone)
            ? card.Memory?.LatestPermanent(card.Ref.CardId)
            : null;
        SourceObject = left?.Ref ?? card.Ref;
    }

    internal void RestoreSourceObject(ObjectRef? value) => SourceObject = value;

    /// <summary>As <see cref="ResolutionContext.SourceView"/>, for the
    /// intervening "if", which is asked outside a resolution.</summary>
    internal IObjectView SourceView(Card card) => ObjectViews.Of(card, SourceObject);

    // Not readonly: each firing copy (NewFiring) gets its own (#4130).
    private Queue<(ObjectRef? Object, Player? Controller, Layers.DurationHistory? History)> _firingStamps = new();
    private Dictionary<Guid, (ObjectRef? Object, Player? Controller, int? Transforms, Layers.DurationHistory? History)> _entryStamps = new();
    private int? _sourceTransformCount;
    private Layers.DurationHistory? _sourceHistory;

    // The objects this ability and its firings waiting for the stack, or on it,
    // refer to.
    IEnumerable<ObjectRef> IHoldsObjects.HeldObjects
    {
        get
        {
            var held = new List<ObjectRef>();
            if (SourceObject is { } current) held.Add(current);
            if (TriggeringObject is { } named) held.Add(named.Object);
            held.AddRange(_held.Objects);
            held.AddRange(AlsoHeld);
            lock (_firingStamps)
            {
                foreach (var stamp in _firingStamps)
                {
                    if (stamp.Object is { } waiting) held.Add(waiting);
                }
                foreach (var stamp in _entryStamps.Values)
                {
                    if (stamp.Object is { } waiting) held.Add(waiting);
                }
            }

            return held;
        }
    }

    /// <summary>For an ability a resolving spell or ability made (CR 603.7): the
    /// object its source was then. Null for an ability of the card itself.</summary>
    private protected virtual ObjectRef? SourceObjectWhenCreated => null;

    /// <summary>CR 701.27f. The source's transform count when the delayed ability was created.</summary>
    private protected virtual int? SourceTransformsWhenCreated => null;

    /// <summary>What a subclass refers to besides its source and the object
    /// that triggered it.</summary>
    private protected virtual IEnumerable<ObjectRef> AlsoHeld => [];

    /// <summary>CR 603.7c — the ability was created to act on objects and none
    /// of them is still that object: it resolves and does nothing.</summary>
    private protected virtual bool HasNothingLeftToActOn => false;

    /// <summary>Stamp the source's controller as the ability triggers, and keep
    /// this firing's <see cref="SourceObject"/> (named by
    /// <see cref="NameSourceObject"/>) and controller for its stack entry;
    /// <paramref name="waitsForTheStack"/> when this firing is queued to be put
    /// on the stack.</summary>
    internal void NoteSourceWhenTriggered(bool waitsForTheStack)
    {
        ControllerWhenTriggered = ControllerNow();
        _sourceHistory = Layers.DurationHistory.Of(Source);
        if (waitsForTheStack) lock (_firingStamps) _firingStamps.Enqueue((SourceObject, ControllerWhenTriggered, _sourceHistory));
    }

    /// <summary>The queued firings were dropped without reaching the stack.</summary>
    internal void ForgetQueuedFirings()
    {
        lock (_firingStamps) _firingStamps.Clear();
    }

    /// <summary>The newest queued firing was undone (CR 732.1).</summary>
    internal void ForgetLatestFiring()
    {
        lock (_firingStamps)
        {
            if (_firingStamps.Count > 0) _firingStamps = new(_firingStamps.Take(_firingStamps.Count - 1));
        }
    }

    /// <summary>The object the firing on the stack as entry <paramref name="entryId"/> is about.</summary>
    internal ObjectRef? SourceObjectOf(Guid entryId)
    {
        lock (_firingStamps) return _entryStamps.TryGetValue(entryId, out var stamp) ? stamp.Object : SourceObject;
    }

    /// <summary>A firing was put on the stack as entry <paramref name="entryId"/>.</summary>
    internal void OnPutOnStack(Guid entryId)
    {
        lock (_firingStamps)
        {
            var (source, controller, history) = _firingStamps.Count > 0
                ? _firingStamps.Dequeue()
                : (SourceObject, ControllerWhenTriggered, _sourceHistory);
            var transforms = this is DelayedTriggeredAbility
                ? SourceTransformsWhenCreated
                : (Source as Card)?.MdfcState?.TransformCount;
            _entryStamps[entryId] = (source, controller, transforms, history);
        }
    }

    /// <summary>Stack entry <paramref name="entryId"/> was removed without
    /// resolving (countered): its firing's stamp is dropped.</summary>
    internal void ForgetStackEntry(Guid entryId)
    {
        lock (_firingStamps) _entryStamps.Remove(entryId);
    }

    /// <summary>Stack entry <paramref name="entryId"/> left the stack (to
    /// resolve): its firing's stamp is the current one.</summary>
    internal void OnTakenFromStack(Guid entryId)
    {
        lock (_firingStamps)
        {
            if (_entryStamps.Remove(entryId, out var stamp))
                (SourceObject, ControllerWhenTriggered, _sourceTransformCount, _sourceHistory) = stamp;
        }
    }

    public TriggeredAbility(
        object source,
        Player controller,
        ITriggerCondition condition,
        IEnumerable<ITarget>? targets = null,
        IEnumerable<IEffect>? effects = null,
        Func<bool>? interveningIf = null,
        IEnumerable<ZoneType>? activeZones = null,
        IEnumerable<TargetRequest>? targetRequests = null,
        Func<bool>? activeWhen = null,
        ModeRequest? modeRequest = null,
        Game.DamageDivisionSpec? damageDivision = null,
        OptionalTriggerPrompt? optionalPrompt = null,
        Func<TriggeredAbility, bool>? interveningIfFor = null,
        Func<TriggeredAbility, IReadOnlyList<TargetRequest>>? targetRequestsFor = null)
    {
        Source = source ?? throw new ArgumentNullException(nameof(source));
        _builtFor = controller ?? throw new ArgumentNullException(nameof(controller));
        Condition = condition ?? throw new ArgumentNullException(nameof(condition));
        ActiveWhen = activeWhen;

        // PLAN 08 — per-game deterministic id. Reseeded from the ambient
        // DeterministicIdSource inside a game scope; Guid.NewGuid() fallback
        // outside one.
        Id = DeterministicIdScope.NewId();
        ReplayTriggerSlot = (Source as Card)?.NextReplayTriggerSlot();
        // Determinism (PLAN 08 prerequisite): order-determining timestamp comes
        // from the per-game logical clock, not wall-clock. Consumed by
        // ApnapOrdering.Triggers (a player's abilities, in the order they
        // triggered). The clock assigns in construction order
        // (the same order UtcNow approximated) so trigger ordering is unchanged
        // but now reproducible on replay.
        Timestamp = LogicalClockScope.Current.NextTimestamp();
        _resolutionState = ResolutionState.NotResolving();
        _interveningIfFor = interveningIfFor;
        InterveningIf = interveningIfFor is null ? interveningIf : () => interveningIfFor(this);
        ActiveZones = activeZones is null
            ? DefaultActiveZones
            : new HashSet<ZoneType>(activeZones);

        _targetRequestsFor = targetRequestsFor;
        TargetRequests = targetRequestsFor?.Invoke(this)
            ?? (targetRequests is null
                ? Array.Empty<TargetRequest>()
                : targetRequests.ToList().AsReadOnly());

        ModeRequest = modeRequest;
        DamageDivision = damageDivision;
        OptionalPrompt = optionalPrompt;

        if (targets != null)
        {
            _targets.AddRange(targets);
        }

        if (effects != null)
        {
            _effects.AddRange(effects);
        }
    }

    /// <summary>
    /// CR 707.2, 603.6a — a copied trigger starts with its own firing state. Its
    /// condition, target requests and effects can close over both its source and
    /// the registered ability itself (for example to read the chosen targets).
    /// </summary>
    public TriggeredAbility RebindTo(object newSource, Player newController)
    {
        ArgumentNullException.ThrowIfNull(newSource);
        ArgumentNullException.ThrowIfNull(newController);
        var binding = Simulation.SimRebinder.ForCopiedAbility(Source, newSource, _builtFor, newController);
        var copy = (TriggeredAbility)binding.Rebind(this)!;
        copy.StartAsCopiedAbility();
        return copy;
    }

    internal void StartAsCopiedAbility()
    {
        Id = DeterministicIdScope.NewId();
        ReplayTriggerSlot = (Source as Card)?.NextReplayTriggerSlot();
        Timestamp = LogicalClockScope.Current.NextTimestamp();
        _resolutionState = ResolutionState.NotResolving();
        _held = HeldTargets.None;
        _chosenModes = null;
        _chosenDamageDivision = null;
        _firingStamps = new();
        _entryStamps = new();
        _firingOf = null;
        Firing = default;
        SourceObject = null;
        ControllerWhenTriggered = null;
        _sourceTransformCount = null;
        _sourceHistory = null;
        if (_targetRequestsFor is { } requests) TargetRequests = requests(this);
    }

    // #4130 — the registered ability this firing was copied from, when the
    // ability triggered again while an earlier firing was still pending or on
    // the stack (see NewFiring). Null on the registered ability itself.
    private TriggeredAbility? _firingOf;

    /// <summary>
    /// #4130 / CR 603.3 — a second firing of this ability while an earlier one
    /// is still pending or on the stack. Each firing is its own object on the
    /// stack (CR 113.7a: an ability on the stack is independent of its source),
    /// so it keeps its own targets, modes, damage division and triggering
    /// player. While the copy resolves, those choices are lent to this
    /// registered ability, so effect closures that read the registered
    /// ability's <see cref="ChosenTargets"/> see the resolving firing's.
    /// </summary>
    internal bool IsFiringOf(TriggeredAbility registered) =>
        ReferenceEquals(this, registered) || ReferenceEquals(_firingOf, registered);

    internal TriggeredAbility NewFiring()
    {
        var copy = FreshInstance();
        copy._firingOf = this;
        if (_interveningIfFor is { } ask) copy.InterveningIf = () => ask(copy);
        if (_targetRequestsFor is { } requests) copy.TargetRequests = requests(copy);
        return copy;
    }

    private TriggeredAbility FreshInstance()
    {
        var copy = (TriggeredAbility)MemberwiseClone();
        copy.Id = DeterministicIdScope.NewId();
        copy.ReplayTriggerSlot = (Source as Card)?.NextReplayTriggerSlot();
        copy._resolutionState = ResolutionState.NotResolving();
        copy._held = HeldTargets.None;
        copy._chosenModes = null;
        copy._chosenDamageDivision = null;
        // CR 603.3 / 400.7 — the firing is stamped when it is queued (its own
        // source stamp, its own stack entry): it must not share the registered
        // ability's per-firing stamps (#4179).
        copy._firingStamps = new();
        copy._entryStamps = new();
        return copy;
    }

    /// <summary>
    /// Store the targets chosen by the controller's agent. Called by
    /// <see cref="TriggerManager.PutPendingTriggersOnStackAsync"/> immediately
    /// before pushing the ability onto the stack.
    /// </summary>
    public void SetChosenTargets(IReadOnlyList<IReadOnlyList<object>> chosen) => _held = HeldTargets.Take(chosen);

    /// <summary>
    /// CR 608.2b — every target this ability chose has become illegal: it
    /// does not resolve. #4601: each target is judged by its requirement's
    /// <see cref="TargetRequest.Spec"/> through
    /// <see cref="Majik.Core.Targeting.TargetEvaluator"/>, the evaluation it was
    /// chosen from: a card that changed zones since it was chosen is a new
    /// object (CR 400.7, <see cref="HeldTarget"/>), and otherwise it must still
    /// be a candidate, judged now for this ability's controller (its filter's
    /// riders, Seal Away's "tapped creature" that untapped, #4403; and
    /// targetability, CR 115.4: hexproof, shroud or protection gained in
    /// response). With no target chosen, nothing is judged.
    /// </summary>
    public bool EveryChosenTargetIsIllegal(GameContext? game) => !RecheckTargets(game).Resolves;

    /// <summary>CR 608.2b (#4601) — this ability's targets still legal, per
    /// slot, as the objects they are now, and whether it resolves at all.</summary>
    private (IReadOnlyList<IReadOnlyList<object>> Legal, bool Resolves) RecheckTargets(GameContext? game) =>
        Majik.Core.Targeting.TargetEvaluator.Recheck(
            TargetRequests, _held, game, new Majik.Core.Targeting.TargetChooser(Controller, Source as ICard, X: Firing.CastX ?? 0)
            { ThatPlayer = TriggeringPlayer, SourceObject = SourceObject });

    /// <summary>
    /// CR 700.2d / CR 603.3 — store the mode index(es) chosen by the
    /// controller's agent for this modal trigger. Called by
    /// <see cref="TriggerManager.PutPendingTriggersOnStackAsync"/> immediately
    /// before pushing the ability onto the stack, mirroring
    /// <see cref="SetChosenTargets"/>. The recorded modes are threaded into
    /// <see cref="ResolutionContext.ChosenModes"/> at resolution.
    /// </summary>
    public void SetChosenModes(IReadOnlyList<int>? chosen) => _chosenModes = chosen;

    /// <summary>
    /// CR 601.2d / CR 119.4 — store the per-target damage split chosen by the
    /// controller's agent for this trigger's <see cref="DamageDivision"/>.
    /// Called by <see cref="TriggerManager.PutPendingTriggersOnStackAsync"/>
    /// immediately after <see cref="SetChosenTargets"/> and before pushing the
    /// ability onto the stack, mirroring <see cref="SetChosenModes"/>. The
    /// recorded allocations are threaded into
    /// <see cref="ResolutionContext.DamageDivision"/> at resolution.
    /// </summary>
    public void SetChosenDamageDivision(IReadOnlyList<Game.DamageAllocation>? chosen) =>
        _chosenDamageDivision = chosen;

    public bool IsTriggered(GameEvent e)
    {
        if (e == null)
        {
            return false;
        }

        var departure = Source is ICard leaver ? LookedBackAtDeparture(e, leaver) : null;
        var looksBack = departure is not null;
        if (Source is ICard card && !ActiveZones.Contains(card.Zone) && !looksBack)
        {
            return false;
        }

        // CR 711.3 — the ability isn't on the object while its face/state gate
        // is false (e.g. a front-face trigger on a back-face-up transform DFC).
        // A leaves-the-battlefield ability looks back at the face that was up
        // as its source left (CR 603.10a).
        if (departure is not null && Source is Card left
                ? !((ActiveWhen?.Invoke() ?? true) && left.WasOnFaceAsItLeft(this, departure.LastKnown ?? left.Memory?.LatestPermanent(left.Ref.CardId)?.Status))
                : !IsActiveFace())
        {
            return false;
        }

        if (!Condition.Matches(e, this)) return false;

        // CR 508.1b, 802.2a — each firing keeps its own attack, so two creatures
        // attacking two players give two firings with two defending players.
        Firing = Firing with
        {
            CastX = e switch
            {
                Domain.DomainEvents.SpellCastEvent cast => cast.Spell.ChosenX,
                CardMovedEvent { ToZone: ZoneType.Battlefield } entry when ReferenceEquals(entry.Card, Source) => entry.CastX,
                _ => null,
            },
            TargetingEntry = (e as Domain.DomainEvents.TargetsChosenEvent)?.TargetingEntry,
            Attack = e is Domain.DomainEvents.CreatureAttacksEvent attack ? TriggeringAttack.Of(attack) : null,
        };
        return true;
    }

    public bool CanBePutOnStack() => InterveningIf?.Invoke() ?? true;

    /// <summary>
    /// CR 603.10a — an ability that triggers on a permanent leaving the
    /// battlefield or on a sacrifice looks back in time: it is judged against
    /// the game immediately before the move, of which the source was part.
    /// Returns the move by which the source left the battlefield, when it is the
    /// event itself ("When this creature dies", #3929) or one of the
    /// simultaneous event the event belongs to (#5293: a Blood Artist dying in a
    /// sweeper sees every other creature dying in it; #5344: a Mayhem Devil
    /// sacrificed with the rest sees each sacrifice); null when the source did
    /// not leave the battlefield in it or the event does not look back (the other
    /// kinds of look-back are #5364's).
    /// </summary>
    private CardMovedEvent? LookedBackAtDeparture(GameEvent e, ICard card)
    {
        var (move, batch) = e switch
        {
            CardMovedEvent { LooksBack: true } moved => (moved, moved.Simultaneous),
            PermanentSacrificedEvent { Move: { } sacrifice } => (sacrifice, sacrifice.Simultaneous),
            _ => (null, null),
        };
        if (move is null) return null;
        var departure = ReferenceEquals(move.Card, card) ? move : batch?.LeaveOf(card);
        return departure is not null && ActiveZones.Contains(ZoneType.Battlefield) ? departure : null;
    }

    /// <summary>
    /// PLAN 01 — resolve the triggered ability's effects (CR 608) on the
    /// async path. Builds a <see cref="ResolutionContext"/> from this
    /// ability's <see cref="Controller"/> + <see cref="ChosenTargets"/> and
    /// the resolver-supplied <paramref name="agent"/> / <paramref name="game"/>
    /// / <paramref name="ct"/>, then awaits each effect in declaration order.
    /// </summary>
    public async ValueTask ResolveAsync(
        IPlayerAgent? agent,
        GameContext? game,
        CancellationToken ct = default)
    {
        if (_resolutionState.IsResolving)
        {
            throw new InvalidOperationException("Ability is already resolving");
        }

        _resolutionState = ResolutionState.Resolving();

        // STAGE 1 — expose the trigger's own source (when it is a battlefield
        // permanent) so effects can read "their source" generically off the
        // context (CR 113.7) rather than capturing a specific permanent.
        var rc = ResolutionContext.For(
                Controller, agent, game, _held.Chosen, ct, source: Source as Permanent)
            with
            {
                TriggeringPlayer = TriggeringPlayer,
                TriggeringObject = TriggeringObject,
                TriggeringAmount = TriggeringAmount,
                TriggeringAttack = TriggeringAttack,
                TargetingEntry = Firing.TargetingEntry,
                SourceObject = SourceObject,
                SourceHistory = _sourceHistory,
                ResolutionHistory = Layers.DurationHistory.Of(Source),
                SourceTransformsWhenTriggered = _sourceTransformCount,
                CopyEffect = CopyEffect,
                ChosenX = Firing.CastX,
                ChosenModes = _chosenModes,
                DamageDivision = _chosenDamageDivision,
            };

        // CR 608.2b — every target illegal: the ability does not resolve, and
        // none of it happens (its "you may" is not asked). #4601: otherwise it
        // does as much as it can and acts on no illegal target: its effects see
        // only the targets still legal.
        var recheck = RecheckTargets(game);
        if (!recheck.Resolves)
        {
            _resolutionState = ResolutionState.Resolved(DateTime.UtcNow);
            return;
        }
        if (!ReferenceEquals(recheck.Legal, _held.Chosen)) rc = rc with { ChosenTargets = recheck.Legal };

        // CR 603.7c / 400.7 — a delayed ability created for objects that have
        // all become new objects affects none of them.
        if (HasNothingLeftToActOn)
        {
            _resolutionState = ResolutionState.Resolved(DateTime.UtcNow);
            ForgetChoices();
            return;
        }

        // CR 603.5 / CR 117.x — an OPTIONAL ("you may") trigger asks its
        // controller at resolution whether to perform the instruction. On a NO
        // the ability resolves as a no-op (no effects run). The agent is the
        // resolver-supplied one, falling back to whoever answers for the
        // controller. Nobody at all ⇒ auto-take, preserving the legacy
        // mandatory-resolution posture every pre-gate "you may" trigger relied
        // on.
        if (OptionalPrompt is { } may)
        {
            var decisions = Decisions.PlayerDecisions.Of(Controller, agent);
            if (decisions.IsSeated(Controller)
                && !await decisions.Ask(new Decisions.YesNo(
                    Controller,
                    new Decisions.DecisionContext(Decisions.DecisionReason.May, may.Question)
                    {
                        Intent = may.Intent,
                        SourceName = (Source as Majik.Core.Cards.ICard)?.Name,
                    }), ct).ConfigureAwait(false))
            {
                _resolutionState = ResolutionState.Resolved(DateTime.UtcNow);
                ForgetChoices();
                return;
            }
        }

        // Attribute any counter performed during this ability's resolution to
        // its controller — "a spell or ability you control counters a spell"
        // (Baral, Chief of Compliance). Mystic Snake / Voidslime counter their
        // target as part of resolving here. Restored afterward.
        var stack = game?.Stack;
        var previousResolutionController = stack?.CurrentResolutionController;
        if (stack is not null) stack.CurrentResolutionController = Controller;
        // #4130 — a second firing lends its choices to the registered ability
        // while it resolves (see NewFiring), and takes the registered ability's
        // own back afterwards.
        var lent = _firingOf?.Lend(_held, _chosenModes, _chosenDamageDivision, Firing,
            (SourceObject, ControllerWhenTriggered));
        var outer = Resolving.Value;
        Resolving.Value = this;
        try
        {
            foreach (var effect in _effects)
            {
                await effect.ExecuteAsync(rc).ConfigureAwait(false);
                await rc.AwaitReturnsAsync().ConfigureAwait(false);
            }
            ModalResolutionTrace.Resolved(Controller, ModalPlay);
        }
        finally
        {
            if (stack is not null) stack.CurrentResolutionController = previousResolutionController;
            Resolving.Value = outer;
            if (lent is { } back)
                _firingOf!.Lend(back.Targets, back.Modes, back.Division, back.Firing, back.Stamp);
        }

        _resolutionState = ResolutionState.Resolved(DateTime.UtcNow);
        ForgetChoices();
    }

    /// <summary>
    /// #4130 / CR 603.3 — the targets, modes and damage division are chosen
    /// anew each time the ability is put on the stack; once it has resolved
    /// none of them may be read by a later firing.
    /// </summary>
    private void ForgetChoices()
    {
        _held = HeldTargets.None;
        _chosenModes = null;
        _chosenDamageDivision = null;
        Firing = Firing with { TargetingEntry = null };
        // CR 603.3a — the firing is over: until the ability triggers again its
        // controller is its source's (a stolen permanent given back).
        ControllerWhenTriggered = null;
    }

    private (HeldTargets Targets, IReadOnlyList<int>? Modes,
        IReadOnlyList<Game.DamageAllocation>? Division, TriggerFiring Firing,
        (ObjectRef? Object, Player? Controller) Stamp) Lend(
        HeldTargets targets, IReadOnlyList<int>? modes,
        IReadOnlyList<Game.DamageAllocation>? division, TriggerFiring firing,
        (ObjectRef? Object, Player? Controller) stamp)
    {
        // The source stamp too (#4179): an effect that reads the registered
        // ability (ExileUntilSourceLeaves.CanExile) sees the resolving firing's.
        var mine = (_held, _chosenModes, _chosenDamageDivision, Firing, (SourceObject, ControllerWhenTriggered));
        (SourceObject, ControllerWhenTriggered) = stamp;
        _held = targets;
        _chosenModes = modes;
        _chosenDamageDivision = division;
        Firing = firing;
        return mine;
    }
}
