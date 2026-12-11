using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Domain.ValueObjects;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Stack;
using Majik.Core.Targeting;

namespace Majik.Core.Abilities;

/// <summary>
/// An activated ability and its rules text. Each activation creates a separate stack object.
/// </summary>
public class ActivatedAbility : IActivatedAbility, IHoldsObjects
{
    private ResolutionState _resolutionState;
    private readonly List<ITarget> _targets = new();
    private readonly List<ICost> _costs = new();
    private readonly List<IEffect> _effects = new();

    // Deferred targeting (Rule 602.2b): target requests are declared at
    // construction time; chosen targets are stored after the activating
    // player's agent responds during ActivationPipeline
    // (_held, below: each as the object it was when chosen).

    // CR 601.2d / CR 119.4 — deferred divide-damage announcement for a
    // "deals N damage divided as you choose among …" ACTIVATED / loyalty
    // ability (the activated-ability analogue of the trigger path's
    // TriggeredAbility.DamageDivision and the spell path's
    // SpellDefinition.DamageDivision). The spec is declared at construction
    // time; the chosen per-target split is recorded after the activating
    // player's agent responds at dispatch time (CR 601.2d, right after
    // ChosenTargets — TurnDriver DispatchActivate + DispatchLoyalty),
    // then threaded into ResolutionContext.DamageDivision at resolve time. Null
    // until prompted (or when the ability deals no divided damage).
    private IReadOnlyList<Game.DamageAllocation>? _chosenDamageDivision;

    public Guid Id { get; private set; }

    /// <summary>
    /// CR 602.2a — for the object put on the stack by an activation, the id of
    /// the ability that was activated (the one printed on / granted to its
    /// source, whose id the client sees on the card). Null on that ability
    /// itself. Display only.
    /// </summary>
    public Guid? ActivatedFromId { get; private set; }

    internal void SetActivatedFrom(Guid abilityId) => ActivatedFromId = abilityId;

    /// <summary>
    /// CR 613.1f / 607.2a — set when this ability is one an object has because
    /// an effect gives it "all activated abilities of" another card (Agatha's
    /// Soul Cauldron): the ability's text as the bearer has it, the card it
    /// came from and the permanent that grants it. Null for an object's own
    /// abilities. Display only; carried onto the object an activation puts on
    /// the stack.
    /// </summary>
    public GrantedAbilityOrigin? GrantedFrom { get; private set; }

    /// <summary>Record where this granted ability came from (see
    /// <see cref="GrantedFrom"/>). Returns this ability.</summary>
    public ActivatedAbility MarkGrantedFrom(GrantedAbilityOrigin origin)
    {
        GrantedFrom = origin ?? throw new ArgumentNullException(nameof(origin));
        return this;
    }

    /// <summary>
    /// The ability's printed name where it has one ("Crew 2"), for showing it to
    /// a player. Null: described by whoever shows it. Display only.
    /// </summary>
    public string? Label { get; init; }

    /// <summary>
    /// CR 702 — the keyword this ability is, when it is a keyword ability built
    /// from the card's printed keyword line ("Unearth", "Cycling",
    /// "Swampcycling"): <see cref="Majik.Core.Keywords.ZoneKeywords"/>. Null
    /// for any other ability.
    /// </summary>
    public string? KeywordName { get; init; }

    /// <summary>
    /// CR 701.27f — for the object an activation put on the stack, how many
    /// times its source had transformed then; null when the source has one face.
    /// </summary>
    public int? SourceTransformsWhenActivated { get; internal set; }

    /// <summary>
    /// CR 113.7a / 602.2 — the object of the source card whose ability was
    /// activated, taken before the costs: a source sacrificed to pay for it is
    /// still the object the ability is about, read through
    /// <see cref="ResolutionContext.SourceView"/>. An effect on "this
    /// permanent" tells it from a later object of the same card with
    /// <see cref="ResolutionContext.SourceIsStillThatPermanent"/> (CR 400.7).
    /// </summary>
    public ObjectRef? SourceObject { get; internal set; }

    /// <summary>What this activation's cost sacrificed.</summary>
    internal Majik.Core.Costs.SacrificeRecord? CostSacrifice { get; set; }

    /// <summary>The attacking creature this activation's cost returned to its
    /// owner's hand (ninjutsu, CR 702.49c).</summary>
    internal Majik.Core.Costs.ReturnedAttacker? CostReturn { get; set; }

    IEnumerable<ObjectRef> IHoldsObjects.HeldObjects
    {
        get
        {
            if (SourceObject is { } source) yield return source;
            if (CostSacrifice is { } sacrificed) yield return sacrificed.Object;
            foreach (var target in _held.Objects) yield return target;
        }
    }

    public Player Controller { get; }
    // CR 707.7: the copy effect that supplied this set of linked abilities.
    internal Layers.Timestamp CopyEffect { get; set; }
    internal int? CopiedFlipFace { get; set; }

    public DateTime Timestamp { get; private set; }
    internal void StartAsCopiedAbility()
    {
        Id = DeterministicIdScope.NewId();
        Timestamp = LogicalClockScope.Current.NextTimestamp();
    }

    public object Source { get; }
    public IReadOnlyList<ITarget> Targets => _targets.AsReadOnly();
    public IReadOnlyList<ICost> Costs => _costs.AsReadOnly();
    public IReadOnlyList<IEffect> Effects => _effects.AsReadOnly();
    public bool IsResolving => _resolutionState.IsResolving;

    /// <summary>
    /// Targeting requests the activating player's agent must satisfy during
    /// <see cref="Majik.Core.Game.Activating.ActivationPipeline"/> (Rule 602.2b).
    /// Empty when the ability needs no targets.
    /// </summary>
    public IReadOnlyList<TargetRequest> TargetRequests { get; }

    /// <summary>
    /// CR 117.1a / 307.5 — "Activate only as a sorcery" rider. When true,
    /// <see cref="Rules.ActionValidator"/> rejects activations outside the
    /// controller's main phase or when the stack is non-empty. Defaults
    /// to false (any-time activation).
    /// </summary>
    public bool IsSorcerySpeed { get; }

    /// <summary>
    /// CR 602.5c / 605.1a — optional "Activate only if &lt;condition&gt;"
    /// gate evaluated against live game state. Distinct from the timing-only
    /// <see cref="IsSorcerySpeed"/> rider: this carries an arbitrary
    /// predicate (Metalcraft, Delirium, "you control a Forest", a hand-size
    /// check, …). <see cref="Rules.ActionValidator"/> and
    /// <see cref="Majik.Core.Game.Activating.ActivationPipeline"/> reject the activation when it
    /// returns false. Null ⇒ no extra gate (always activatable, subject to
    /// the usual timing rules). Re-evaluated on every call so the condition
    /// reflects current state.
    /// </summary>
    private readonly Func<bool>? _canActivateCheck;

    /// <summary>
    /// CR 602.5c / 605.1a — context-aware variant of the "Activate only if"
    /// gate. When set, it is preferred over the context-less
    /// <see cref="_canActivateCheck"/> IF a live <see cref="GameContext"/> is
    /// available at the activation-legality check (the bot's
    /// <c>LegalActionEnumerator</c> and the live driver both have one in scope).
    /// Lets the gate read live game state — the opponent set, per-turn tallies —
    /// that a captured build-time resolver can't reach on the production routed
    /// build (Hired Claw's "an opponent lost life this turn"). Null ⇒ no
    /// context-aware gate; the engine falls back to <see cref="_canActivateCheck"/>.
    /// </summary>
    private readonly Func<GameContext, bool>? _canActivateCheckCtx;

    /// <summary>
    /// CR 602.5c — true iff this ability's "Activate only if" condition (if
    /// any) is currently satisfied. Always true when no gate was supplied.
    /// Re-evaluates the predicate on each call. Context-less form; callers that
    /// hold a <see cref="GameContext"/> should prefer
    /// <see cref="CanActivateNow(GameContext)"/> so a context-aware gate fires.
    /// </summary>
    public bool CanActivateNow() => CanActivateNow(null);

    /// <summary>
    /// CR 602.5c — context-aware overload. Prefers the context-aware gate
    /// (<see cref="_canActivateCheckCtx"/>) when one was supplied AND a non-null
    /// <paramref name="game"/> is available; otherwise falls back to the
    /// context-less <see cref="_canActivateCheck"/> (so call sites without a
    /// GameContext still gate correctly). Always true when neither gate was
    /// supplied.
    /// </summary>
    public bool CanActivateNow(GameContext? game)
    {
        if (_canActivateCheckCtx != null && game != null)
        {
            return _canActivateCheckCtx(game);
        }
        return _canActivateCheck?.Invoke() ?? true;
    }

    /// <summary>
    /// The "Activate only if" gate predicate, exposed so the activation
    /// service can mirror it onto the copy it puts on the stack (CR 602.4 —
    /// the stack object must carry the same characteristics as the
    /// original). Null when no gate was supplied.
    /// </summary>
    public Func<bool>? CanActivateCheck => _canActivateCheck;

    /// <summary>
    /// The context-aware "Activate only if" gate predicate, exposed so the
    /// activation service can mirror it onto the stack copy (CR 602.4). Null
    /// when no context-aware gate was supplied.
    /// </summary>
    public Func<GameContext, bool>? CanActivateCheckCtx => _canActivateCheckCtx;

    /// <summary>
    /// The targets chosen by the activating player's agent (parallel
    /// list-of-lists matching <see cref="TargetRequests"/>). Populated by
    /// <see cref="SetChosenTargets"/> after the agent responds. Effects
    /// should read from here, not from the legacy <see cref="Targets"/>
    /// collection.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<object>> ChosenTargets => _held.Chosen;

    internal int MinimumX { get; init; }

    /// <summary>
    /// CR 601.2d / CR 119.4 — the "deals N damage divided as you choose among …"
    /// announcement spec for an ACTIVATED / loyalty ability. Declared at
    /// construction (the activated-ability analogue of
    /// <see cref="TriggeredAbility.DamageDivision"/> and
    /// <see cref="SpellDefinition.DamageDivision"/>). The live driver's
    /// dispatcher (TurnDriver DispatchActivate + DispatchLoyalty)
    /// spots it, prompts the activating player's agent for the per-target split
    /// right after targets are chosen (CR 601.2d), and records the answer via
    /// <see cref="SetChosenDamageDivision"/>. Null ⇒ the ability deals no
    /// divided damage and no division prompt is raised.
    /// </summary>
    public DamageDivisionSpec? DamageDivision { get; }

    /// <summary>
    /// CR 601.2d / CR 119.4 — the per-target division announced by the
    /// activating player's agent for this ability's <see cref="DamageDivision"/>.
    /// Populated by <see cref="SetChosenDamageDivision"/> at dispatch time
    /// (mirrored onto the stack copy by <see cref="Majik.Core.Game.Activating.ActivationPipeline"/>),
    /// then threaded into <see cref="ResolutionContext.DamageDivision"/> at
    /// resolution. Null when no division was prompted (no spec, no agent, or an
    /// empty target slot) — the resolution effect falls back to its own even
    /// split.
    /// </summary>
    public IReadOnlyList<Game.DamageAllocation>? ChosenDamageDivision => _chosenDamageDivision;

    /// <summary>
    /// STAGE 2/3 (re-sourceable abilities) — provenance flag asserting that
    /// EVERY effect of this ability reads its source / subject off the live
    /// <see cref="ResolutionContext"/> (its own <see cref="ResolutionContext.Source"/>,
    /// <see cref="Controller"/>, or <see cref="ChosenTargets"/>) rather than
    /// capturing a specific authoring permanent in a closure. When true, the
    /// whole ability is SOUND to re-home via <see cref="RebindTo"/>: costs
    /// already re-home (Stage 1) and the effects re-source themselves at
    /// resolution. When false (the default), a re-sourced copy may still
    /// reference the ORIGINAL source through a captured closure, so a consumer
    /// like Agatha's Soul Cauldron must NOT blindly RebindTo it.
    ///
    /// <para>
    /// Set true only by build paths that have audited every effect they emit
    /// — currently the data-driven CardDef path
    /// (<see cref="Majik.Core.CardData.Definitions.CardDefActivatedAbility"/>),
    /// whose self-source verbs (pump / connive / explore) were migrated to read
    /// <see cref="ResolutionContext.Source"/>, with all other verbs already
    /// scoped to the controller / chosen targets. Preserved across
    /// <see cref="RebindTo"/>.
    /// </para>
    /// </summary>
    public bool RebindSafe { get; init; }

    /// <summary>
    /// The definition this ability was made from (<see cref="Majik.Core.Definitions.FrameDef"/>),
    /// when its card is a definition card; null for an ability built by an old route. The
    /// ability holds the record and its card, never a closure over a factory's locals.
    /// </summary>
    public Majik.Core.Layers.AbilityDef? Definition { get; init; }

    /// <summary>CR 602.5b — "Activate only once each turn": once for each
    /// object that has the ability (CR 400.7). The one mechanism for that
    /// rider: card code keeps no per-turn lock of its own (guard:
    /// OnceEachTurnLockGuardTests).</summary>
    public bool OnceEachTurn { get; init; }

    /// <summary>How often a turn a <see cref="OnceEachTurn"/> ability may be
    /// activated now, where an effect changes "once" ("can boast twice during
    /// each of your turns rather than once"). Asked about the object that has
    /// the ability, so it captures nothing. Null: once.</summary>
    public Func<Cards.Card, int>? TimesEachTurn { get; init; }

    /// <summary>CR 602.5b — the object that has the ability has used this
    /// turn's activations of it.</summary>
    internal bool IsUsedUpOnTurn(int turn) =>
        OnceEachTurn && Source is Cards.Card card
        && card.TimesActivatedOnTurn(UseKey, turn) >= (TimesEachTurn?.Invoke(card) ?? 1);

    /// <summary>CR 602.5b — an activation on turn <paramref name="turn"/>.</summary>
    internal void CountUseOnTurn(int turn)
    {
        if (OnceEachTurn && Source is Cards.Card card) card.NoteActivatedOnTurn(UseKey, turn);
    }

    // An ability an effect grants is made again whenever the grant changes, so
    // it is told apart by where it comes from, not by its instance.
    private string UseKey =>
        GrantedFrom is { } granted ? $"{granted.FromCardId}:{granted.Text}" : Label ?? Id.ToString();

    /// <summary>
    /// CR 113.6 / 602.1 — the zone the ability is activated from when its text
    /// says so but no cost names the zone ("Return this card from your
    /// graveyard to the battlefield": Scrapheap Scrounger). Null: the zone a
    /// cost names, else the battlefield (<see cref="ActivationZone.Of"/>).
    /// </summary>
    public Majik.Core.Zones.ZoneType? ActivatedFrom { get; init; }

    /// <summary>
    /// CR 113.6 — a second zone the ability works from, beside
    /// <see cref="ActivatedFrom"/>: commander ninjutsu works from the hand and
    /// from the command zone (CR 702.49d). Null: one zone only
    /// (<see cref="ActivationZone.WorksFrom"/>).
    /// </summary>
    public Majik.Core.Zones.ZoneType? AlsoActivatedFrom { get; init; }

    /// <summary>
    /// #3981 — what the ability's resolution acts on, for a player choosing
    /// whether to activate it: false when resolving it now would change
    /// nothing (Ugin's Labyrinth's "return the exiled card" with nothing
    /// exiled; Spymaster's Vault's connive X with X = 0). It is not a rule:
    /// the ability stays legal to activate (CR 602.2), and null means it acts
    /// on something whenever it is activated. The bot does not propose an
    /// activation for which it returns false (the full-game gate's no-change
    /// rule, applied before choosing).
    /// </summary>
    public Func<GameContext, bool>? WouldChangeSomething { get; init; }

    /// <summary>
    /// Like <see cref="WouldChangeSomething"/>, but reads the ability's own
    /// <see cref="Source"/> (passed in) instead of capturing a card in a
    /// closure, so it stays true to the permanent that has the ability after
    /// <see cref="RebindTo"/> re-homes it (Agatha's Soul Cauldron grants Adapt
    /// to a creature that already has +1/+1 counters: the gate must read the
    /// bearer, not the exiled card). Carried over by <see cref="RebindTo"/>.
    /// </summary>
    public Func<GameContext, object, bool>? WouldChangeSourceSomething { get; init; }

    /// <summary>
    /// #4219 - graveyard hate: the ability's only effect exiles cards from
    /// graveyards (Relic of Progenitus, Tormod's Crypt, Nihil Spellbomb). Not a
    /// rule; the bots hold such an ability until there is a graveyard threat
    /// (<see cref="Majik.Core.Players.Agents.GraveyardHateActivationPolicy"/>).
    /// Preserved across <see cref="RebindTo"/>.
    /// </summary>
    public bool ExilesGraveyardCards { get; init; }

    /// <summary>
    /// True for the stack object of a loyalty ability whose cost raised its
    /// planeswalker's loyalty (CR 606.4: a "+N" ability). That cost, paid as the
    /// ability is put on the stack, is a change in itself even when the effect
    /// does nothing (Karn's +1 with no artifact to animate), so the activation
    /// is not a no-change one.
    /// </summary>
    public bool RaisedLoyaltyAsCost { get; init; }

    /// <summary>
    /// False when the ability declares (<see cref="WouldChangeSomething"/> or
    /// <see cref="WouldChangeSourceSomething"/>) that resolving it now would
    /// change nothing. Not a rule: activating stays legal (CR 602.2).
    /// </summary>
    public bool WouldChangeAnythingNow(GameContext ctx) =>
        (WouldChangeSomething is null || WouldChangeSomething(ctx))
        && (WouldChangeSourceSomething is null || WouldChangeSourceSomething(ctx, Source));

    public ActivatedAbility(
        object source,
        Player controller,
        IEnumerable<ITarget>? targets = null,
        IEnumerable<ICost>? costs = null,
        IEnumerable<IEffect>? effects = null,
        IEnumerable<TargetRequest>? targetRequests = null,
        bool sorcerySpeed = false,
        Func<bool>? canActivateCheck = null,
        bool rebindSafe = false,
        Func<GameContext, bool>? canActivateCheckCtx = null,
        DamageDivisionSpec? damageDivision = null)
    {
        if (source == null)
        {
            throw new ArgumentNullException(nameof(source));
        }

        if (controller == null)
        {
            throw new ArgumentNullException(nameof(controller));
        }

        Source = source;
        Controller = controller;
        // PLAN 08 — per-game deterministic id. Reseeded from the ambient
        // DeterministicIdSource inside a game scope; Guid.NewGuid() fallback
        // outside one.
        Id = Majik.Core.Game.DeterministicIdScope.NewId();
        Timestamp = DateTime.UtcNow;
        IsSorcerySpeed = sorcerySpeed;
        RebindSafe = rebindSafe;
        DamageDivision = damageDivision;
        _canActivateCheck = canActivateCheck;
        _canActivateCheckCtx = canActivateCheckCtx;
        _resolutionState = ResolutionState.NotResolving();

        TargetRequests = targetRequests is null
            ? Array.Empty<TargetRequest>()
            : targetRequests.ToList().AsReadOnly();

        if (targets != null)
        {
            _targets.AddRange(targets);
        }

        if (costs != null)
        {
            _costs.AddRange(costs);
        }

        if (effects != null)
        {
            _effects.AddRange(effects);
        }
    }

    /// <summary>
    /// CR 707.2 — re-instantiate this activated ability bound to a new source
    /// permanent + controller, preserving the structural fields (costs,
    /// effects, target requests, sorcery-speed rider, "activate only if" gate).
    /// Used by the copy machinery to mirror a SOURCE permanent's printed
    /// activated abilities onto the COPY so the copy can activate them as its
    /// own (the stack object is sourced from the copy via
    /// <see cref="Majik.Core.Game.Activating.ActivationPipeline"/>).
    ///
    /// STAGE 1 — COSTS re-home. Each <see cref="AdditionalCost"/> whose captured
    /// permanent is reference-equal to this ability's own <see cref="Source"/>
    /// is rebound to <paramref name="newSource"/> via
    /// <see cref="AdditionalCost.RebindSource"/>, so a re-sourced ability taps /
    /// sacrifices the NEW source rather than the original permanent. Mana costs
    /// and non-matching costs pass through unchanged.
    ///
    /// STAGE 2/3 — EFFECTS are REUSED (the same <see cref="IEffect"/> objects)
    /// and re-home iff they read their source off the live
    /// <see cref="ResolutionContext"/> (<see cref="ResolutionContext.Source"/> =
    /// the new source at resolution, since the rebound ability's own
    /// <see cref="Source"/> is <paramref name="newSource"/>). The
    /// <see cref="RebindSafe"/> flag (preserved here) records whether EVERY
    /// effect does so; a caller that requires soundness (Agatha's grant) only
    /// re-homes abilities for which it is true. Effects that still capture the
    /// ORIGINAL source in a closure (un-migrated bespoke factory abilities,
    /// <see cref="RebindSafe"/> = false) are NOT made sound by this method — the
    /// caller must gate on the flag.
    /// </summary>
    public ActivatedAbility RebindTo(object newSource, Player newController) =>
        new(
            source: newSource ?? throw new ArgumentNullException(nameof(newSource)),
            controller: newController ?? throw new ArgumentNullException(nameof(newController)),
            targets: _targets.Count > 0 ? _targets : null,
            // STAGE 1 — re-home source-capturing costs onto the new source so
            // the rebound ability pays its cost with the new permanent. Two
            // re-home seams are consulted in order: AdditionalCost ({T} /
            // sacrifice) via its bespoke RebindSource, and the bare
            // counter-payment costs (add / remove +1/+1 or charge counter) via
            // the IRebindableCost interface. Any other ICost passes through
            // untouched (mana / pay-life carry no source permanent).
            costs: _costs.Count > 0
                ? _costs.Select(c => c switch
                {
                    AdditionalCost ac => ac.RebindSource(Source, newSource),
                    IRebindableCost rc => rc.RebindTo(Source, newSource),
                    _ => c,
                })
                : null,
            effects: _effects.Count > 0 ? _effects : null,
            // A target spec reads "you" from whoever is choosing (CR 109.5),
            // so a re-sourced "target creature you control" offers the new
            // controller's board with the requests as they are.
            targetRequests: TargetRequests.Count > 0
                ? TargetRequests
                : null,
            sorcerySpeed: IsSorcerySpeed,
            canActivateCheck: _canActivateCheck,
            rebindSafe: RebindSafe,
            canActivateCheckCtx: _canActivateCheckCtx,
            // CR 601.2d — a re-sourced copy still deals the same divided damage;
            // the chosen split is re-announced per activation, so only the
            // declarative SPEC carries over (not the per-activation _chosenDamageDivision).
            damageDivision: DamageDivision)
        {
            Label = Label,
            KeywordName = KeywordName,
            MinimumX = MinimumX,
            ActivatedFrom = ActivatedFrom,
            OnceEachTurn = OnceEachTurn,
            TimesEachTurn = TimesEachTurn,
            AlsoActivatedFrom = AlsoActivatedFrom,
            WouldChangeSourceSomething = WouldChangeSourceSomething,
            ExilesGraveyardCards = ExilesGraveyardCards,
            RaisedLoyaltyAsCost = RaisedLoyaltyAsCost,
            Definition = Definition,
        };

    /// <summary>CR 707.10 — a copy has the original activation's choices and effects.</summary>
    internal StackActivation CopyOnStack(Player controller)
    {
        var copy = new StackActivation(Source, controller, Targets, effects: Effects,
            targetRequests: TargetRequests, damageDivision: DamageDivision)
        {
            ChosenX = (this as StackActivation)?.ChosenX,
            ActivatedFromId = ActivatedFromId,
            SourceObject = SourceObject,
            SourceTransformsWhenActivated = SourceTransformsWhenActivated,
            CostSacrifice = CostSacrifice,
            CostReturn = CostReturn,
            GrantedFrom = GrantedFrom,
            Label = Label,
            KeywordName = KeywordName,
            RaisedLoyaltyAsCost = RaisedLoyaltyAsCost,
            _held = _held,
            _chosenDamageDivision = _chosenDamageDivision,
        };
        return copy;
    }

    /// <summary>
    /// Store the targets chosen by the activating player's agent. Called by
    /// <see cref="Majik.Core.Game.Activating.ActivationPipeline"/> after the agent
    /// responds to each <see cref="TargetRequest"/>.
    /// </summary>
    public void SetChosenTargets(IReadOnlyList<IReadOnlyList<object>> chosen) => _held = HeldTargets.Take(chosen);

    // A retained target that has left does not become a target again when a
    // copy is announced (CR 400.7, 707.10c). Legality of the remaining objects
    // is a separate check made at resolution.
    internal IReadOnlyList<object> CurrentHeldTargets() =>
        _held.Slots.SelectMany(slot => slot.Select(target => target.Current)).OfType<object>().ToArray();

    /// <summary>CR 602.2b / 400.7 — the object an activation puts on the stack
    /// has the targets chosen for it, each as the object it was when chosen
    /// (before the costs were paid).</summary>
    internal void KeepTargetsOf(ActivatedAbility activated) => _held = activated._held;

    // CR 115.7 and 707.10c: change one chosen position, leaving every other identity
    // intact (including one that is now illegal). The stack announces the change.
    internal bool TryReplaceHeldTarget(int slot, int index, object replacement, GameContext game)
    {
        if ((uint)slot >= (uint)_held.Chosen.Count || (uint)slot >= (uint)TargetRequests.Count) return false;
        var request = TargetRequests[slot];
        var who = new TargetChooser(Controller, Source, X: (this as StackActivation)?.ChosenX ?? 0)
            { SourceObject = SourceObject, Self = this };
        var current = _held.Slots[slot].Select(target => target.Current ?? target).ToArray();
        if (!TargetEvaluator.CanReplace(request.Spec, current, index, replacement, game.AsSeenBy(Controller), who))
            return false;
        if (!TargetCollection.AllowsRelatedReplacement(TargetRequests, _held.Chosen, slot, index, replacement))
            return false;
        if (DamageDivision?.TargetSlotIndex == slot && _chosenDamageDivision is { } division)
        {
            var previous = _held.Chosen[slot][index];
            _chosenDamageDivision = division.Select(share => ReferenceEquals(share.Target, previous)
                ? share with { Target = replacement } : share).ToArray();
        }
        _held = _held.Replace(slot, index, replacement);
        return true;
    }

    /// <summary>CR 732.1 — an action that puts back the targets, X and division
    /// this ability holds now, for an activation that is reversed.</summary>
    internal Action RestoreChoicesAsNow()
    {
        var (held, division) = (_held, _chosenDamageDivision);
        return () => (_held, _chosenDamageDivision) = (held, division);
    }

    // CR 400.7 — each chosen target as the object it was when chosen.
    private HeldTargets _held = HeldTargets.None;

    /// <summary>
    /// CR 608.2b (#4601) — this ability's targets still legal as it resolves,
    /// per slot, and whether it resolves at all: each target must still be the
    /// object that was chosen (a card that changed zones is a new object,
    /// CR 400.7, <see cref="HeldTarget"/>) and is judged by its requirement's
    /// <see cref="TargetRequest.Spec"/> through <see cref="TargetEvaluator"/>,
    /// the evaluation it was chosen from, for this ability's controller (a
    /// rider that stopped holding or hexproof, shroud or protection gained in
    /// response makes it illegal, CR 115.4). If it has targets and all are
    /// illegal it does not resolve; otherwise it acts on the legal ones only.
    /// </summary>
    private (IReadOnlyList<IReadOnlyList<object>> Legal, bool Resolves) RecheckTargets(GameContext? game) =>
        TargetEvaluator.Recheck(TargetRequests, _held, game,
            new TargetChooser(Controller, Source, X: (this as StackActivation)?.ChosenX ?? 0) { SourceObject = SourceObject });

    /// <summary>
    /// CR 601.2d / CR 119.4 — record the per-target damage division announced by
    /// the activating player's agent for this ability's <see cref="DamageDivision"/>.
    /// Called by the activation stages (CR 601.2d) right after the targets are
    /// chosen, before the ability is put
    /// on the stack; threaded into <see cref="ResolutionContext.DamageDivision"/>
    /// at resolution. Null clears any prior split (no-op fallback to even split).
    /// </summary>
    public void SetChosenDamageDivision(IReadOnlyList<Game.DamageAllocation>? chosen) =>
        _chosenDamageDivision = chosen;

    /// <summary>
    /// PLAN 01 — resolve the ability's effects (CR 608) on the async path.
    /// Builds a <see cref="ResolutionContext"/> from this ability's
    /// <see cref="Controller"/> + <see cref="ChosenTargets"/> and the
    /// resolver-supplied <paramref name="agent"/> / <paramref name="game"/> /
    /// <paramref name="ct"/>, then awaits each effect in declaration order.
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

        // STAGE 1 — expose the ability's own source (when it is a battlefield
        // permanent) so effects can read "their source" generically off the
        // context (CR 113.7) rather than capturing a specific permanent.
        var rc = ResolutionContext.For(
            Controller, agent, game, _held.Chosen, ct, source: Source as Cards.Permanent,
            chosenX: (this as StackActivation)?.ChosenX)
            with
            {
                // CR 601.2d / CR 119.4 — thread the agent-announced per-target
                // split (recorded at dispatch) so the deal-damage effect reads
                // ResolutionContext.DamageDivision instead of an even-split
                // fallback. Null on a non-divided ability / no-agent path.
                DamageDivision = _chosenDamageDivision,
                SourceTransformsWhenActivated = SourceTransformsWhenActivated,
                SourceObject = SourceObject,
                CopyEffect = CopyEffect,
                CostSacrifice = CostSacrifice,
                CostReturn = CostReturn,
            };

        // CR 608.2b (#4601) — every target illegal: the ability does not
        // resolve; otherwise its effects see only the targets still legal.
        var recheck = RecheckTargets(game);
        if (!recheck.Resolves)
        {
            _resolutionState = ResolutionState.Resolved(DateTime.UtcNow);
            return;
        }
        if (!ReferenceEquals(recheck.Legal, _held.Chosen)) rc = rc with { ChosenTargets = recheck.Legal };

        // Attribute any counter performed during this ability's resolution to
        // its controller — "a spell or ability you control counters a spell"
        // (Baral, Chief of Compliance). Restored afterward.
        var stack = game?.Stack;
        var previousResolutionController = stack?.CurrentResolutionController;
        if (stack is not null) stack.CurrentResolutionController = Controller;
        try
        {
            // Resolution logic (Rule 608) — await each effect in order.
            foreach (var effect in _effects)
            {
                await effect.ExecuteAsync(rc).ConfigureAwait(false);
                await rc.AwaitReturnsAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            if (stack is not null) stack.CurrentResolutionController = previousResolutionController;
        }

        _resolutionState = ResolutionState.Resolved(DateTime.UtcNow);
    }
}

/// <summary>CR 602.2a–b. The ability put on the stack has its own announcement choices.</summary>
internal sealed class StackActivation(
    object source, Player controller, IEnumerable<ITarget>? targets = null,
    IEnumerable<ICost>? costs = null, IEnumerable<IEffect>? effects = null,
    IEnumerable<TargetRequest>? targetRequests = null, bool sorcerySpeed = false,
    Func<bool>? canActivateCheck = null, Func<GameContext, bool>? canActivateCheckCtx = null,
    DamageDivisionSpec? damageDivision = null)
    : ActivatedAbility(source, controller, targets, costs, effects, targetRequests, sorcerySpeed,
        canActivateCheck, canActivateCheckCtx: canActivateCheckCtx, damageDivision: damageDivision)
{
    public int? ChosenX { get; init; }
}
