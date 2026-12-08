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
    // controller's agent responds at stack-entry time.
    private IReadOnlyList<IReadOnlyList<object>> _chosenTargets =
        Array.Empty<IReadOnlyList<object>>();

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
    /// (#4225); before it triggers, and for a delayed trigger (CR 603.7d) or a
    /// source off the battlefield, the player it was built for.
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
    public DateTime Timestamp { get; }
    public object Source { get; }
    public IReadOnlyList<ITarget> Targets => _targets.AsReadOnly();
    public IReadOnlyList<IEffect> Effects => _effects.AsReadOnly();
    public bool IsResolving => _resolutionState.IsResolving;
    public ITriggerCondition Condition { get; }
    public Func<bool>? InterveningIf { get; private set; }

    // CR 603.4 — an intervening "if" that asks about its own firing.
    private readonly Func<TriggeredAbility, bool>? _interveningIfFor;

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
    public IReadOnlyList<TargetRequest> TargetRequests { get; }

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
            return _chosenTargets;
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
    /// CR 603.3 — the player identified by THIS trigger's event as it was
    /// evaluated (the "that player" / triggering player), captured by the
    /// trigger condition the moment it matches and read back by an UNTARGETED
    /// resolve effect that punishes the triggering player (e.g. Ash Zealot's
    /// "deals 3 damage to that player"). This is the declarative analogue of the
    /// boxed-closure idiom the hand-rolled Ash Zealot / Eidolon factories use:
    /// the condition stamps it before the ability goes on the stack, so the
    /// captured player is the correct "that player" by resolution time. Null
    /// when no trigger has identified a player (or the slot was never used). The
    /// slot is reused per-instance — the engine reuses one ability instance
    /// across re-fires, so the same single-instance overwrite posture as the
    /// hand-rolled boxed idiom applies (CR 603.3 — drained before re-evaluation
    /// in the ordinary priority loop).
    /// </summary>
    public Player? TriggeringPlayer { get; private set; }

    /// <summary>
    /// Stamp the triggering player (CR 603.3) — called by a trigger condition as
    /// it matches, so an untargeted "deal N damage to that player" effect can
    /// read it at resolution off <see cref="ResolutionContext.TriggeringPlayer"/>.
    /// </summary>
    public void SetTriggeringPlayer(Player? player) => TriggeringPlayer = player;

    /// <summary>
    /// CR 603.3 — the "it" / "that creature" the trigger event named, stamped
    /// by the condition as it matches and read at resolution off
    /// <see cref="ResolutionContext.TriggeringObject"/>. Kept per firing like
    /// <see cref="TriggeringPlayer"/>, so two creatures attacking at once each
    /// get their own.
    /// </summary>
    public TriggeringObject? TriggeringObject { get; private set; }

    /// <summary>Stamp the object the trigger event named (CR 603.3), as it
    /// currently is (CR 400.7).</summary>
    public void SetTriggeringObject(Cards.Card card) => SetTriggeringObject(card, card.Ref);

    /// <summary>Stamp an object of <paramref name="card"/> that the trigger event
    /// named and that may be gone already (the permanent that left).</summary>
    public void SetTriggeringObject(Cards.Card card, ObjectRef named) =>
        TriggeringObject = new TriggeringObject(card, named);

    internal void RestoreTriggeringObject(TriggeringObject? value) => TriggeringObject = value;

    /// <summary>
    /// CR 603.2 / 119.9 — the "that much" / "that many" of the trigger event (the
    /// life gained or lost), stamped by the condition as it matches. Kept per
    /// firing like <see cref="TriggeringPlayer"/>, so two gains while the first
    /// trigger waits each keep their own amount.
    /// </summary>
    public int? TriggeringAmount { get; private set; }

    /// <summary>Stamp the amount of the trigger event
    /// (<see cref="TriggeringAmount"/>).</summary>
    public void SetTriggeringAmount(int? amount) => TriggeringAmount = amount;

    /// <summary>
    /// CR 400.7 — the zone-change count of the ability's source card at the
    /// moment the ability triggered (stamped by
    /// <see cref="TriggerManager.EvaluateTriggers"/>). A source that has left
    /// its zone since is a new object, even if it is back on the battlefield
    /// (flickered in response), and an effect that acts for "this permanent"
    /// can tell (<see cref="ResolutionContext.SourceIsTheObjectThatTriggered"/>).
    /// Null when the source is not a card or the ability was resolved without
    /// triggering (a unit test resolving it directly).
    /// <para>CR 603.3 — the engine puts the same ability object on the stack
    /// once per firing, so the stamp is kept per firing: each firing's stamp
    /// waits in order until that firing is put on the stack, is then held for
    /// its stack entry, and is made current again as that entry is popped to
    /// resolve. A flickered source's old firing therefore still sees the old
    /// object even after the new object's firing re-stamped the ability.</para>
    /// </summary>
    public int? SourceZoneChangesWhenTriggered { get; private set; }

    /// <summary>
    /// CR 603.10a / 113.7a — the object of the source card this firing is about:
    /// for an ability that looks back at its source leaving the battlefield the
    /// permanent that left, otherwise the object the source is as it triggers.
    /// Effects read it through <see cref="ResolutionContext.SourceView"/>. Kept
    /// per firing like <see cref="SourceZoneChangesWhenTriggered"/>. Null when
    /// the source is not a card or the ability did not trigger.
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
    private Queue<(int? Zones, ObjectRef? Object, Player? Controller)> _firingStamps = new();
    private Dictionary<Guid, (int? Zones, ObjectRef? Object, Player? Controller)> _entryStamps = new();

    // The objects this ability and its firings waiting for the stack, or on it,
    // refer to.
    IEnumerable<ObjectRef> IHoldsObjects.HeldObjects
    {
        get
        {
            var held = new List<ObjectRef>();
            if (SourceObject is { } current) held.Add(current);
            if (TriggeringObject is { } named) held.Add(named.Object);
            held.AddRange(AlsoHeld);
            lock (_firingStamps)
            {
                foreach (var stamp in _firingStamps.Concat(_entryStamps.Values))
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

    /// <summary>What a subclass refers to besides its source and the object
    /// that triggered it.</summary>
    private protected virtual IEnumerable<ObjectRef> AlsoHeld => [];

    /// <summary>CR 603.7c — the ability was created to act on objects and none
    /// of them is still that object: it resolves and does nothing.</summary>
    private protected virtual bool HasNothingLeftToActOn => false;

    /// <summary>Stamp <see cref="SourceZoneChangesWhenTriggered"/> as the
    /// ability triggers; <paramref name="waitsForTheStack"/> when this firing
    /// is queued to be put on the stack.</summary>
    internal void NoteSourceWhenTriggered(bool waitsForTheStack)
    {
        SourceZoneChangesWhenTriggered = (Source as Cards.Card)?.ZoneChangeCount;
        ControllerWhenTriggered = SourceController();
        if (waitsForTheStack) lock (_firingStamps) _firingStamps.Enqueue((SourceZoneChangesWhenTriggered, SourceObject, ControllerWhenTriggered));
    }

    /// <summary>The queued firings were dropped without reaching the stack.</summary>
    internal void ForgetQueuedFirings()
    {
        lock (_firingStamps) _firingStamps.Clear();
    }

    /// <summary>A firing was put on the stack as entry <paramref name="entryId"/>.</summary>
    internal void OnPutOnStack(Guid entryId)
    {
        lock (_firingStamps)
        {
            if (_firingStamps.Count > 0) _entryStamps[entryId] = _firingStamps.Dequeue();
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
            if (_entryStamps.Remove(entryId, out var stamp)) (SourceZoneChangesWhenTriggered, SourceObject, ControllerWhenTriggered) = stamp;
        }
    }

    /// <summary>
    /// CR 610.3 — not a triggered ability in the rules' sense: the one-shot
    /// effect an "until" duration creates, performed immediately after its event
    /// (the return of a card exiled "until this leaves the battlefield"). It
    /// never goes on the stack, so no player can respond to it:
    /// <see cref="TriggerManager.EvaluateTriggers"/> resolves it as the event
    /// happens. Built by <see cref="Primitives.ExileUntilSourceLeaves"/>.
    /// </summary>
    public bool ResolvesAtOnce { get; init; }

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
        Func<TriggeredAbility, bool>? interveningIfFor = null)
    {
        Source = source ?? throw new ArgumentNullException(nameof(source));
        _builtFor = controller ?? throw new ArgumentNullException(nameof(controller));
        Condition = condition ?? throw new ArgumentNullException(nameof(condition));
        ActiveWhen = activeWhen;

        // PLAN 08 — per-game deterministic id. Reseeded from the ambient
        // DeterministicIdSource inside a game scope; Guid.NewGuid() fallback
        // outside one.
        Id = DeterministicIdScope.NewId();
        // Determinism (PLAN 08 prerequisite): order-determining timestamp comes
        // from the per-game logical clock, not wall-clock. Consumed by
        // ApnapOrdering (.ThenBy(t => t.Timestamp)) + TriggerManager
        // (OrderBy(t => t.Timestamp)). The clock assigns in construction order
        // (the same order UtcNow approximated) so trigger ordering is unchanged
        // but now reproducible on replay.
        Timestamp = LogicalClockScope.Current.NextTimestamp();
        _resolutionState = ResolutionState.NotResolving();
        _interveningIfFor = interveningIfFor;
        InterveningIf = interveningIfFor is null ? interveningIf : () => interveningIfFor(this);
        ActiveZones = activeZones is null
            ? DefaultActiveZones
            : new HashSet<ZoneType>(activeZones);

        TargetRequests = targetRequests is null
            ? Array.Empty<TargetRequest>()
            : targetRequests.ToList().AsReadOnly();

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
    /// CR 707.2 — re-instantiate this triggered ability bound to a new source
    /// permanent + controller, preserving the structural fields (condition,
    /// effects, target requests, intervening-if, active zones, active-face
    /// gate). Used by the copy machinery to mirror a SOURCE permanent's printed
    /// triggered abilities onto the COPY: the copy's instance gates its zone /
    /// trigger checks on the copy (CR 711.3 / 603), and conditions that read
    /// <c>ability.Source</c> / <c>ability.Controller</c> see the copy.
    ///
    /// NOTE (v1 boundary): effect closures that captured the ORIGINAL source
    /// permanent directly (rather than reading it from the ability) still point
    /// at the original — those abilities must be rebuilt by a bespoke per-card
    /// rebind. This generic rebind is correct for the common case where the
    /// ability references only its own <see cref="Source"/> / <see cref="Controller"/>.
    /// </summary>
    public TriggeredAbility RebindTo(object newSource, Player newController) =>
        new(
            source: newSource ?? throw new ArgumentNullException(nameof(newSource)),
            controller: newController ?? throw new ArgumentNullException(nameof(newController)),
            condition: Condition,
            targets: _targets.Count > 0 ? _targets : null,
            effects: _effects.Count > 0 ? _effects : null,
            interveningIf: _interveningIfFor is null ? InterveningIf : null,
            activeZones: ActiveZones,
            targetRequests: TargetRequests.Count > 0 ? TargetRequests : null,
            activeWhen: ActiveWhen,
            modeRequest: ModeRequest,
            damageDivision: DamageDivision,
            optionalPrompt: OptionalPrompt,
            interveningIfFor: _interveningIfFor) { IsReflexive = IsReflexive, ResolvesAtOnce = ResolvesAtOnce };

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
        var copy = (TriggeredAbility)MemberwiseClone();
        copy._firingOf = this;
        copy.Id = DeterministicIdScope.NewId();
        copy._resolutionState = ResolutionState.NotResolving();
        copy._chosenTargets = Array.Empty<IReadOnlyList<object>>();
        copy._chosenModes = null;
        copy._chosenDamageDivision = null;
        // CR 603.3 / 400.7 — the firing is stamped when it is queued (its own
        // source stamp, its own stack entry): it must not share the registered
        // ability's per-firing stamps (#4179).
        copy._firingStamps = new();
        copy._entryStamps = new();
        if (_interveningIfFor is { } ask) copy.InterveningIf = () => ask(copy);
        return copy;
    }

    /// <summary>
    /// Store the targets chosen by the controller's agent. Called by
    /// <see cref="TriggerManager.PutPendingTriggersOnStackAsync"/> immediately
    /// before pushing the ability onto the stack.
    /// </summary>
    public void SetChosenTargets(IReadOnlyList<IReadOnlyList<object>> chosen)
    {
        _chosenTargets = chosen ?? Array.Empty<IReadOnlyList<object>>();
        // CR 400.7 — a card that changes zones is a new object: remember each
        // chosen card's zone-change count, for the CR 608.2b check.
        _targetZoneChanges = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);
        foreach (var slot in _chosenTargets)
            foreach (var t in slot)
                if (t is Majik.Core.Cards.Card card) _targetZoneChanges[card] = card.ZoneChangeCount;
    }

    private Dictionary<object, int> _targetZoneChanges = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// CR 608.2b — every target this ability chose has become illegal: it
    /// does not resolve. #4601: each target is judged by its requirement's
    /// <see cref="TargetRequest.Spec"/> through
    /// <see cref="Majik.Core.Targeting.TargetEvaluator"/>, the evaluation it was
    /// chosen from: a card that changed zones since it was chosen is a new
    /// object (CR 400.7), and otherwise it must still be a candidate, judged now
    /// for this ability's controller (its filter's riders, Seal Away's "tapped
    /// creature" that untapped, #4403; and targetability, CR 115.4: hexproof,
    /// shroud or protection gained in response). With no target chosen,
    /// nothing is judged.
    /// </summary>
    public bool EveryChosenTargetIsIllegal(GameContext? game) => !RecheckTargets(game).Resolves;

    /// <summary>CR 608.2b (#4601) — this ability's targets still legal, per
    /// slot, and whether it resolves at all.</summary>
    private (IReadOnlyList<IReadOnlyList<object>> Legal, bool Resolves) RecheckTargets(GameContext? game)
    {
        if (TargetRequests.Count == 0) return (_chosenTargets, true);
        return Majik.Core.Targeting.TargetEvaluator.Recheck(
            TargetRequests, _chosenTargets, game,
            new Majik.Core.Targeting.TargetChooser(Controller, Source as ICard),
            t => !(t is Majik.Core.Cards.Card card && _targetZoneChanges.TryGetValue(card, out var zc)
                && card.ZoneChangeCount != zc));
    }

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

        var looksBack = Source is ICard leaver && LooksBackAtItsOwnLeave(e, leaver);
        if (Source is ICard card && !ActiveZones.Contains(card.Zone) && !looksBack)
        {
            return false;
        }

        // CR 711.3 — the ability isn't on the object while its face/state gate
        // is false (e.g. a front-face trigger on a back-face-up transform DFC).
        // A leaves-the-battlefield ability looks back at the face that was up
        // as its source left (CR 603.10a).
        if (looksBack && Source is Card left
                ? !((ActiveWhen?.Invoke() ?? true) && left.WasOnFaceAsItLeft(this, LeftAs(e, left)))
                : !IsActiveFace())
        {
            return false;
        }

        return Condition.Matches(e, this);
    }

    // The source as it last existed, for an event about it leaving.
    private static PermanentState? LeftAs(GameEvent e, Card source) =>
        (e as CardMovedEvent)?.LastKnown ?? source.Memory?.LatestPermanent(source.Ref.CardId)?.Status;

    public bool CanBePutOnStack() => InterveningIf?.Invoke() ?? true;

    /// <summary>
    /// CR 603.10a — a leaves-the-battlefield ability "looks back in time": it
    /// triggers on its own source leaving the battlefield, though the source
    /// is no longer there when the move is announced ("When this creature
    /// leaves the battlefield", "When this creature dies"). #3929.
    /// </summary>
    private bool LooksBackAtItsOwnLeave(GameEvent e, ICard card) =>
        e is CardMovedEvent { FromZone: ZoneType.Battlefield } left
        && left.ToZone != ZoneType.Battlefield
        && ReferenceEquals(left.Card, card)
        && ActiveZones.Contains(ZoneType.Battlefield);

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
                Controller, agent, game, _chosenTargets, ct, source: Source as Permanent)
            with
            {
                TriggeringPlayer = TriggeringPlayer,
                TriggeringObject = TriggeringObject,
                SourceZoneChangesWhenTriggered = SourceZoneChangesWhenTriggered,
                SourceObject = SourceObject,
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
        if (!ReferenceEquals(recheck.Legal, _chosenTargets)) rc = rc with { ChosenTargets = recheck.Legal };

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
        // resolver-supplied one, falling back to the controller's registered
        // agent (the AgentRegistry seam the v1 binder closures already use). No
        // agent at all ⇒ auto-take, preserving the legacy mandatory-resolution
        // posture every pre-gate "you may" trigger relied on.
        if (OptionalPrompt is { } may)
        {
            var promptAgent = agent
                ?? Players.Agents.AgentRegistry.Get(Controller);
            if (promptAgent != null)
            {
                var perform = await promptAgent
                    .ChooseOptionalAsync(may.Question, may.Intent, (Source as Majik.Core.Cards.ICard)?.Name, ct)
                    .ConfigureAwait(false);
                if (!perform)
                {
                    _resolutionState = ResolutionState.Resolved(DateTime.UtcNow);
                    ForgetChoices();
                    return;
                }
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
        var lent = _firingOf?.Lend(_chosenTargets, _chosenModes, _chosenDamageDivision, TriggeringPlayer, TriggeringObject,
            TriggeringAmount, (SourceZoneChangesWhenTriggered, SourceObject, ControllerWhenTriggered));
        var outer = Resolving.Value;
        Resolving.Value = this;
        try
        {
            foreach (var effect in _effects)
            {
                await effect.ExecuteAsync(rc).ConfigureAwait(false);
            }
        }
        finally
        {
            if (stack is not null) stack.CurrentResolutionController = previousResolutionController;
            Resolving.Value = outer;
            if (lent is { } back)
                _firingOf!.Lend(back.Targets, back.Modes, back.Division, back.Player, back.Object, back.Amount, back.Stamp);
        }

        _resolutionState = ResolutionState.Resolved(DateTime.UtcNow);
        ForgetChoices();
    }

    /// <summary>
    /// CR 610.3 — make an "until" duration's return
    /// (<see cref="ResolvesAtOnce"/>): not a stack object, it happens inside
    /// the event that ends the duration, so it cannot wait for anyone. Its
    /// effects ask nothing (<see cref="Effect.ExecuteNow"/> throws otherwise).
    /// </summary>
    internal void ResolveAtOnce()
    {
        if (_resolutionState.IsResolving)
        {
            throw new InvalidOperationException("Ability is already resolving");
        }

        _resolutionState = ResolutionState.Resolving();
        var outer = Resolving.Value;
        Resolving.Value = this;
        try
        {
            foreach (var effect in _effects)
            {
                if (effect is not Effect immediate)
                    throw new InvalidOperationException($"'{effect.Description}' cannot run at once.");
                immediate.ExecuteNow();
            }
        }
        finally
        {
            Resolving.Value = outer;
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
        _chosenTargets = Array.Empty<IReadOnlyList<object>>();
        _chosenModes = null;
        _chosenDamageDivision = null;
        // CR 603.3a — the firing is over: until the ability triggers again its
        // controller is its source's (a stolen permanent given back).
        ControllerWhenTriggered = null;
    }

    private (IReadOnlyList<IReadOnlyList<object>> Targets, IReadOnlyList<int>? Modes,
        IReadOnlyList<Game.DamageAllocation>? Division, Player? Player, TriggeringObject? Object, int? Amount,
        (int? Zones, ObjectRef? Object, Player? Controller) Stamp) Lend(
        IReadOnlyList<IReadOnlyList<object>> targets, IReadOnlyList<int>? modes,
        IReadOnlyList<Game.DamageAllocation>? division, Player? player, TriggeringObject? triggering, int? amount,
        (int? Zones, ObjectRef? Object, Player? Controller) stamp)
    {
        // The source stamp too (#4179): an effect that reads the registered
        // ability (ExileUntilSourceLeaves.CanExile) sees the resolving firing's.
        var mine = (_chosenTargets, _chosenModes, _chosenDamageDivision, TriggeringPlayer, TriggeringObject,
            TriggeringAmount, (SourceZoneChangesWhenTriggered, SourceObject, ControllerWhenTriggered));
        (SourceZoneChangesWhenTriggered, SourceObject, ControllerWhenTriggered) = stamp;
        _chosenTargets = targets;
        _chosenModes = modes;
        _chosenDamageDivision = division;
        TriggeringPlayer = player;
        TriggeringObject = triggering;
        TriggeringAmount = amount;
        return mine;
    }
}
