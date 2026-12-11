using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Domain.ValueObjects;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Stack;
using Majik.Core.Targeting;
using Majik.Core.Zones;

namespace Majik.Core.Spells;

/// <summary>
/// Represents a spell on the stack.
/// </summary>
public class Spell : ISpell, IHoldsObjects
{
    private ResolutionState _resolutionState;
    private readonly List<ITarget> _targets = new();
    private readonly List<ICost> _costs = new();
    private readonly List<IEffect> _effects = new();

    public Guid Id { get; internal set; }
    public Player Controller { get; }
    public DateTime Timestamp { get; }
    public ICard Card { get; }
    internal ModalResolution? ModalPlay { get; set; }
    public IReadOnlyList<ITarget> Targets => _targets.AsReadOnly();
    public IReadOnlyList<ICost> Costs => _costs.AsReadOnly();
    public IReadOnlyList<IEffect> Effects => _effects.AsReadOnly();
    public bool IsResolving => _resolutionState.IsResolving;

    /// <summary>
    /// The spell's CURRENT targets (CR 601.2c, 115.7), flattened in
    /// announcement order: target slots in order, then each slot's picks. This
    /// is the one representation every reader and writer uses: the cast flow
    /// fills it (<see cref="SetCastTargets"/>), redirect effects rewrite it
    /// (Spellskite, Misdirection, Deflecting Swat … CR 115.7), the CR 608.2b
    /// recheck reads it, and resolution builds the effects from it
    /// (<see cref="ResolveAsync"/>). Copies fill it directly.
    /// <para>CR 400.7 — each target is held as the object it was when it became
    /// this spell's target (<see cref="HeldTarget"/>), whoever wrote it: a card
    /// that has changed zones since, even back to the same zone, is a new
    /// object and no longer the spell's target.</para>
    /// </summary>
    public IList<object> ChosenTargets => _chosen;

    private readonly HeldTargetList _chosen = new();

    // Slot sizes of a cast spell's targets (one per target request), so the
    // flat ChosenTargets can be cut back into the slots its EffectFactory reads.
    private int[]? _slotSizes;
    // Rebuilds the effects for a given set of slots (SpellCastFlow's effect
    // pipeline), and the targets the current effects were built for.
    private SpellEffectBuilder? _rebuildEffects;
    private object[]? _effectsBuiltFor;
    // The live game the spell is resolving in, for the per-request recheck.
    private GameContext? _resolvingIn;

    /// <summary>
    /// CR 601.2c — <see cref="ChosenTargets"/> cut into one slot per target
    /// request, in announcement order (a view: it always reflects redirects).
    /// Null for spells not cast through SpellCastFlow (copies, test spells).
    /// Setting it (tests) replaces <see cref="ChosenTargets"/>.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<object>>? AnnouncedTargets
    {
        get
        {
            if (_slotSizes is null) return null;
            var slots = new List<IReadOnlyList<object>>(_slotSizes.Length);
            var i = 0;
            foreach (var size in _slotSizes)
            {
                slots.Add(ChosenTargets.Skip(i).Take(size).ToArray());
                i += size;
            }
            return slots;
        }
        internal set => SetCastTargets(value ?? Array.Empty<IReadOnlyList<object>>(), null);
    }

    /// <summary>
    /// CR 601.2c — record the targets announced for this spell: fills
    /// <see cref="ChosenTargets"/> and remembers the slot shape.
    /// <paramref name="rebuildEffects"/> rebuilds the spell's effects for given
    /// slots, starting with the announced targets.
    /// </summary>
    internal void SetCastTargets(
        IReadOnlyList<IReadOnlyList<object>> slots,
        SpellEffectBuilder? rebuildEffects)
    {
        ChosenTargets.Clear();
        foreach (var slot in slots) foreach (var t in slot) ChosenTargets.Add(t);
        _slotSizes = slots.Select(s => s.Count).ToArray();
        _rebuildEffects = rebuildEffects;
        if (rebuildEffects is not null) BuildEffects(rebuildEffects, slots, ChosenTargets.ToArray());
    }

    /// <summary>
    /// CR 707.10 — a copy has the original's targets, slot shape and target
    /// requests, so the CR 608.2b recheck judges the copy as it does the
    /// original. A copy of a spell cast through SpellCastFlow gets its own
    /// effects, built by the same pipeline as the original's for the copy's
    /// targets and controller (CR 707.10, 707.10c): new targets chosen for the
    /// copy are acted on, and a target illegal as the copy resolves is skipped
    /// (CR 608.2b, through <see cref="SyncEffectsWithTargets"/>). A spell with
    /// no effect pipeline (a test spell) lends the copy its effect list.
    /// </summary>
    internal void CopyTargetsFrom(Spell original)
    {
        RetargetRequests = original.RetargetRequests;
        // Each as the object the original's target is (CR 707.10, 400.7).
        _chosen.ReplaceWith(original._chosen.AllHeld);
        _slotSizes = original._slotSizes?.ToArray();
        _rebuildEffects = original._rebuildEffects;
        if (_rebuildEffects is not null && _slotSizes is not null)
        {
            _effectsBuiltFor = null;
            SyncEffectsWithTargets();
        }
    }

    /// <summary>
    /// CR 707.10c — the new targets chosen for a copy, one list per target
    /// slot of the original. The slot record (and so the copy's own effects,
    /// rebuilt as it resolves) follows the new choice, which may change the
    /// number of targets in a slot ("up to" requests).
    /// <para>CR 400.7 — a target of a slot in <paramref name="chosenAnew"/> was
    /// chosen for the copy and is held as the object it is now, also when it is
    /// the card the original targeted (which may have left and come back
    /// since). A target the copy kept stays the object the original's is.</para>
    /// </summary>
    internal void SetCopyTargetSlots(
        IReadOnlyList<IReadOnlyList<object>> slots, IReadOnlyCollection<int>? chosenAnew = null)
    {
        var previous = _chosen.AllHeld.ToList();
        var held = new List<HeldTarget>();
        for (var slot = 0; slot < slots.Count; slot++)
        {
            var anew = chosenAnew?.Contains(slot) == true;
            foreach (var t in slots[slot])
            {
                var kept = anew ? null : previous.FirstOrDefault(p => ReferenceEquals(p.Chosen, t));
                held.Add(kept ?? HeldTarget.Take(t));
            }
        }
        _chosen.ReplaceWith(held);
        // A slot record the choice no longer fits (a different number of
        // targets) is dropped; the kept targets still keep their objects
        // (CR 400.7).
        if (_slotSizes is not null && slots.Count == _slotSizes.Length)
            _slotSizes = slots.Select(s => s.Count).ToArray();
        else if (held.Count != previous.Count)
            _slotSizes = null;
    }

    /// <summary>
    /// CR 115.7 — a redirect changes the target at <paramref name="index"/> to
    /// <paramref name="newTarget"/>. The new target is held to the same rules
    /// as an announced one from here on (CR 608.2b): the same object, still
    /// targetable, still meeting the target request of its slot.
    /// </summary>
    public void RedirectTarget(int index, object newTarget)
    {
        ArgumentNullException.ThrowIfNull(newTarget);
        var alreadyTargeted = ChosenTargets.Any(target => StackEntry.SameTarget(target, newTarget));
        // Taken as the object it is now (CR 400.7).
        ChosenTargets[index] = newTarget;
        // CR 115.7, 601.2c — the new target becomes a target of this spell
        // (ward, "becomes the target of"; #5300).
        if (!alreadyTargeted)
            Majik.Core.Stack.OntoTheStack.TargetsChanged(Controller?.Game?.Services.EventBus, this, [newTarget]);
    }

    /// <summary>
    /// CR 115.7 — change the target at <paramref name="index"/> to
    /// <paramref name="newTarget"/> only if it is a legal target for this
    /// spell: not the spell itself (CR 115.5), not the current target,
    /// targetable by the spell (hexproof, shroud, protection), and, with the
    /// live game, offered by the slot's target request for the spell's
    /// controller (the pool the cast offered). False, with nothing changed,
    /// otherwise ("if the new target is illegal, the target doesn't change").
    /// </summary>
    public bool TryRedirectTarget(int index, object newTarget, GameContext? game = null)
    {
        if (!IsLegalNewTarget(index, newTarget, game)) return false;
        RedirectTarget(index, newTarget);
        return true;
    }

    /// <summary>The legal new targets for the slot at <paramref name="index"/>
    /// among <paramref name="candidates"/> (see <see cref="TryRedirectTarget"/>).</summary>
    public bool IsLegalNewTarget(int index, object newTarget, GameContext? game)
    {
        ArgumentNullException.ThrowIfNull(newTarget);
        if (index < 0 || index >= ChosenTargets.Count) return false;
        if (ReferenceEquals(newTarget, this) || ReferenceEquals(newTarget, ChosenTargets[index])) return false;
        // #4601 — CR 115.7: the new target must be legal for the slot's
        // requirement, by the one evaluation (TargetEvaluator) the cast offered
        // the old one from and the CR 608.2b recheck reads.
        var who = new Majik.Core.Targeting.TargetChooser(Controller, Card) { Self = this };
        if (RequestForTarget(index) is { } request && AnnouncedTargets is { } slots)
        {
            var withinSlot = index;
            for (var slot = 0; slot < slots.Count; slot++)
            {
                var picks = slots[slot];
                if (withinSlot < picks.Count)
                    return TargetEvaluator.CanReplace(request.Spec, picks, withinSlot, newTarget,
                            game is null ? null : AsController(game), who)
                        && TargetCollection.AllowsRelatedReplacement(RetargetRequests!, slots, slot, withinSlot, newTarget);
                withinSlot -= picks.Count;
            }
        }
        return Majik.Core.Targeting.TargetCandidateService.IsTargetableBy(newTarget, Controller, Card);
    }

    /// <summary>The live pool the slot's request offers this spell's
    /// controller (the cast's pool, with the category fallback). A spell that
    /// recorded no request for the slot (a copy, a test spell) gets every
    /// player and battlefield permanent; <see cref="IsLegalNewTarget"/> then
    /// filters.</summary>
    public IReadOnlyList<object> CandidatesForTarget(int index, GameContext game)
    {
        if (RequestForTarget(index) is { } request)
            return Majik.Core.Targeting.TargetCollection.ResolveLivePool(request, AsController(game), source: Card);
        return game.AllPlayers.Cast<object>()
            .Concat(game.AllPlayers.SelectMany(p => p.Zones.Battlefield.GetCards()))
            .ToList();
    }

    private GameContext AsController(GameContext game) =>
        ReferenceEquals(game.Self, Controller)
            ? game
            : new GameContext(Controller, game.AllPlayers, game.ActivePlayer, game.TurnNumber,
                game.CurrentPhase, game.Stack, game.LandPlayAvailable, game.TurnState)
            {
                RefusesUnimplementedCards = game.RefusesUnimplementedCards,
            };

    /// <summary>The target request that governs <see cref="ChosenTargets"/>[<paramref name="index"/>]
    /// (CR 601.2c), when the cast recorded one per slot.</summary>
    public TargetRequest? RequestForTarget(int index)
    {
        if (_slotSizes is null || RetargetRequests is not { } reqs || reqs.Count != _slotSizes.Length) return null;
        var at = 0;
        for (var slot = 0; slot < _slotSizes.Length; slot++)
        {
            at += _slotSizes[slot];
            if (index < at) return reqs[slot];
        }
        return null;
    }

    /// <summary>
    /// CR 608.2b — whether the target at <paramref name="index"/> of
    /// <see cref="ChosenTargets"/> is still legal.
    /// <para>For every spell, however it was built: CR 400.7 — it is still the
    /// object it was when it became this spell's target (announced, written to
    /// <see cref="ChosenTargets"/>, or redirected via <see cref="RedirectTarget"/>;
    /// <see cref="HeldTarget.Current"/>). A card that has changed zones since is
    /// a new object.</para>
    /// <para>For a spell cast through SpellCastFlow, also #4601 — CR 608.2b /
    /// 115.4: it is still a candidate for its slot's requirement, by the
    /// evaluation the cast offered it from
    /// (<see cref="Majik.Core.Targeting.TargetEvaluator.StillLegal(TargetSpec, HeldTarget, GameContext?, TargetChooser)"/>
    /// on the request's <see cref="TargetRequest.Spec"/>), judged now (with
    /// <paramref name="game"/>, or the game it is resolving in) for the spell's
    /// controller: its filter still picks it out (a rider that stopped holding,
    /// "tapped", "power or toughness 1 or less", "nonblack", "you don't
    /// control", makes it illegal) and the spell can still target it (hexproof,
    /// shroud, protection gained in response).</para>
    /// <para>A slot with no requirement recorded is judged by the first and
    /// targetability alone; a spell built without the cast pipeline (a test's,
    /// with no targets announced) by the first alone.</para>
    /// </summary>
    public bool IsTargetLegal(int index) => IsTargetLegal(index, null);

    /// <inheritdoc cref="IsTargetLegal(int)"/>
    public bool IsTargetLegal(int index, GameContext? game) => LegalTarget(index, game) is not null;

    /// <summary>The target at <paramref name="index"/> as the object it is now
    /// (CR 708.8: for a permanent turned face up, another card than the one
    /// chosen), or null when it is illegal (<see cref="IsTargetLegal(int)"/>).</summary>
    private object? LegalTarget(int index, GameContext? game)
    {
        // CR 400.7 — the same object it was when it became a target.
        if (_chosen.Held(index).Current is not { } target) return null;
        if (_slotSizes is null) return target;

        // #4601 — CR 608.2b: still a candidate for its slot's requirement, by
        // the one evaluation the cast offered it from (TargetEvaluator): its
        // filter (the request's pool or gatherer, or the engine's reading of
        // its phrase with every rider: "tapped", "power 1 or less", "nonblack",
        // "you don't control"), judged now for the spell's controller, and
        // targetable by this spell (CR 115.4: hexproof, shroud, protection).
        var who = new Majik.Core.Targeting.TargetChooser(
            Controller, Card, SourceIsSpell: true,
            X: ChosenX ?? 0) { Self = this };
        game ??= _resolvingIn;
        if (RequestForTarget(index) is { } request)
            return Majik.Core.Targeting.TargetEvaluator.StillLegal(request.Spec, target, game, who) ? target : null;

        // A slot with no requirement recorded (a copy of a spell cast with
        // none): the same object, and targetable by this spell.
        return Majik.Core.Targeting.TargetCandidateService.IsTargetableBy(target, Controller, Card) ? target : null;
    }

    /// <summary>
    /// CR 115.7 / 608.2b — make the effects act on the spell's current, legal
    /// targets. Effects are built at cast time and hold their targets, so when
    /// a redirect changed <see cref="ChosenTargets"/>, or a target has become
    /// illegal, the effects are rebuilt through the cast's effect pipeline:
    /// from the current targets, with each illegal one replaced by
    /// <see cref="IllegalTarget.Instance"/> (an object no effect acts on: "the
    /// spell doesn't perform any actions on it", CR 608.2b). A spell whose
    /// every target is illegal never gets here (StackResolver counters it).
    /// A copy rebuilds through the original's pipeline for the copy's own
    /// controller (CR 707.10). No-op for spells without a rebuild (test spells).
    /// </summary>
    private object[] SyncEffectsWithTargets()
    {
        var current = new object[ChosenTargets.Count];
        for (var i = 0; i < current.Length; i++)
            current[i] = LegalTarget(i, null) ?? IllegalTarget.Instance;
        if (_rebuildEffects is null || _slotSizes is null) return current;
        if (_effectsBuiltFor is not null && current.Length == _effectsBuiltFor.Length
            && current.Zip(_effectsBuiltFor).All(p => ReferenceEquals(p.First, p.Second)))
            return current;

        var slots = new List<IReadOnlyList<object>>(_slotSizes.Length);
        var at = 0;
        foreach (var size in _slotSizes)
        {
            slots.Add(current.Skip(at).Take(size).ToArray());
            at += size;
        }
        BuildEffects(_rebuildEffects, slots, current);
        return current;
    }

    private void BuildEffects(SpellEffectBuilder build, IReadOnlyList<IReadOnlyList<object>> slots, object[] current)
    {
        var rebuilt = build(this, slots);
        _effects.Clear();
        _effects.AddRange(rebuilt);
        _effectsBuiltFor = current;
    }

    /// <summary>
    /// CR 608.2 / CR 715.3d — optional override of the post-resolution
    /// destination zone. Stamped by <see cref="Majik.Core.Game.SpellCastFlow"/>
    /// from <see cref="Majik.Core.Costs.IAlternativeCost.PostResolutionZone"/>
    /// when the cast used an alt-cost that re-routes destination (Adventure
    /// → Exile so a creature card cast as Adventure does not enter the
    /// battlefield). Read by <see cref="Majik.Core.Services.StackResolver"/>
    /// in preference to the printed-type default when non-null.
    /// </summary>
    public ZoneType? PostResolutionZoneOverride { get; set; }

    /// <summary>
    /// CR 118 — "no mana was spent to cast this spell" sentinel. Stamped by
    /// <see cref="Majik.Core.Game.SpellCastFlow"/> when the resolved total
    /// cost (printed + X + alt-cost overrides + Delve / cost reductions) is
    /// <c>ManaCost.Zero</c>. Read by triggers gated on the free-cast posture
    /// — Roiling Vortex's "Whenever a player casts a spell, if no mana was
    /// spent to cast it, …" is the prototypical consumer. Defaults to
    /// <c>false</c> so hand-built test spells without an explicit stamp are
    /// treated as normal (mana-paid) casts.
    /// </summary>
    public bool WasFreeCast { get; set; }

    /// <summary>
    /// CR 118.10 — "the amount of mana spent to cast this spell." The total
    /// mana value of the cost actually paid for this cast: printed cost + X
    /// (its chosen value, CR 107.3) + additional costs (Kicker pips) − cost
    /// reductions (Delve / Convoke / Improvise / Affinity), i.e. the mana
    /// value of the same resolved <c>totalCost</c> that drives
    /// <see cref="WasFreeCast"/> (<see cref="WasFreeCast"/> is exactly this
    /// being zero). Stamped by
    /// <see cref="Majik.Core.Game.SpellCastFlow"/> alongside
    /// <see cref="WasFreeCast"/> and mirrored onto the underlying
    /// <see cref="Majik.Core.Cards.Card.TotalManaSpentThisCast"/>.
    ///
    /// <para>This is the magnitude sibling of the per-color spent-count
    /// ledger (<see cref="Majik.Core.Cards.Card.PendingCastColorCounts"/>):
    /// the count ledger answers "how much of color X" (Adamant /
    /// Sunburst / hybrid Incarnations); this answers "how much in total"
    /// — the gate the Opus / Selfie-Shot / Adamant-total ("if {N} or more
    /// mana was spent to cast it") payoffs read off the watched spell.
    /// Convoke / Improvise pay with tapped creatures / artifacts, NOT mana,
    /// so those reductions correctly lower this total (CR 118.10 — only
    /// mana counts). Defaults to <c>0</c> so hand-built test spells without
    /// an explicit stamp report "no mana spent".</para>
    /// </summary>
    public int TotalManaSpentThisCast { get; set; }

    /// <summary>
    /// CR 702.138b — "escaped" runtime sentinel. Stamped <c>true</c> by
    /// <see cref="Majik.Core.Game.SpellCastFlow"/> when the cast used an
    /// <see cref="Majik.Core.Costs.EscapeAlternativeCost"/> alt-cost.
    /// Read by downstream gates that branch on "escaped"-ness:
    /// <see cref="Majik.Core.CardData.Factories.UroTitanFactory"/>'s
    /// "sacrifice it unless it escaped" trigger is the canonical
    /// consumer; future <em>escapes with [counters]</em> wiring
    /// (CR 702.138c) reads the same flag on the resolving spell to gate
    /// the ETB-with-counters replacement.
    ///
    /// Defaults to <c>false</c> so hand-built test spells without an
    /// explicit stamp are treated as normal (non-escape) casts.
    /// </summary>
    public bool WasCastForEscape { get; set; }

    /// <summary>
    /// CR 702.62d / 702.62g — "cast via suspend" runtime sentinel on
    /// the resolving spell. Stamped <c>true</c> by
    /// <see cref="Majik.Core.Game.SpellCastFlow"/> when the cast used a
    /// <see cref="Majik.Core.Costs.CastFromExileAlternativeCost"/> whose
    /// <see cref="Majik.Core.Costs.CastFromExileAlternativeCost.IsSuspendCast"/>
    /// flag is set. Read by downstream gates that branch on the
    /// suspend-cast posture; the matching
    /// <see cref="Majik.Core.Cards.Card.WasCastFromSuspend"/> mirror
    /// stamps the underlying card for resolve-body reads.
    ///
    /// Defaults to <c>false</c> so hand-built test spells without an
    /// explicit stamp are treated as non-suspend casts.
    /// </summary>
    public bool WasCastFromSuspend { get; set; }

    /// <summary>
    /// CR 601.2 / CR 113.5 — "cast from hand" runtime sentinel on the
    /// resolving spell. Stamped <c>true</c> by
    /// <see cref="Majik.Core.Game.SpellCastFlow"/> when the resolving
    /// spell's source zone (the zone the card was in immediately before
    /// the stack push) was <see cref="Majik.Core.Zones.ZoneType.Hand"/>.
    /// Read by stack-side gates on the "if you cast it from your hand"
    /// branch — Bedlam Reveler's ETB intervening-if is the canonical
    /// consumer; the matching <see cref="Majik.Core.Cards.Card.WasCastFromHand"/>
    /// mirror stamps the underlying card for resolve-body reads after
    /// Stack → Battlefield.
    ///
    /// Defaults to <c>false</c> so hand-built test spells without an
    /// explicit stamp are treated as non-hand casts.
    /// </summary>
    public bool WasCastFromHand { get; set; }

    /// <summary>
    /// CR 601.2 / CR 113.5 — "cast from library" runtime sentinel on the
    /// resolving spell. Stamped <c>true</c> by
    /// <see cref="Majik.Core.Game.SpellCastFlow"/> when the resolving
    /// spell's source zone was <see cref="Majik.Core.Zones.ZoneType.Library"/>.
    /// Read by ETB intervening-if clauses that gate on the "if it was cast
    /// from your library" branch — Fblthp, the Lost's ETB is the canonical
    /// consumer; the matching <see cref="Majik.Core.Cards.Card.WasCastFromLibrary"/>
    /// mirror stamps the underlying card for resolve-body reads after
    /// Stack → Battlefield.
    ///
    /// Defaults to <c>false</c> so hand-built test spells without an
    /// explicit stamp are treated as non-library casts.
    /// </summary>
    public bool WasCastFromLibrary { get; set; }

    /// <summary>
    /// CR 601.2 / CR 113.5 — "cast from a graveyard" runtime sentinel on the
    /// resolving spell. Stamped <c>true</c> by
    /// <see cref="Majik.Core.Game.SpellCastFlow"/> when the resolving spell's
    /// source zone (the zone the card was in immediately before the stack
    /// push) was <see cref="Majik.Core.Zones.ZoneType.Graveyard"/> — i.e. the
    /// spell was cast via Flashback / Escape / Disturb / a "you may cast …
    /// from your graveyard" permission (CR 702.34 / 702.138 / 702.143).
    /// Read by graveyard-cast triggers that punish "whenever a player casts a
    /// spell from a graveyard" (Ash Zealot) — the trigger reads it off the
    /// live <see cref="Majik.Core.Domain.DomainEvents.SpellCastEvent"/>'s spell
    /// synchronously, so no <see cref="Majik.Core.Cards.Card"/> mirror is
    /// needed (the read happens at cast time, not after the card resolves).
    ///
    /// Defaults to <c>false</c> so hand-built test spells without an explicit
    /// stamp are treated as non-graveyard casts.
    /// </summary>
    public bool WasCastFromGraveyard { get; set; }

    /// <summary>
    /// CR 702.33b — "kicked" runtime sentinel on the resolving spell.
    /// Stamped <c>true</c> by <see cref="Majik.Core.Game.SpellCastFlow"/>
    /// when the cast layered a paid
    /// <see cref="Majik.Core.Costs.KickerAdditionalCost"/>. Read by
    /// downstream rules / triggers that branch on the kicker decision
    /// (Burst Lightning's deals-4-instead-of-2 toggle is the canonical
    /// consumer; future kicker-bearing factories that key triggers on
    /// "if [spell] was kicked" read off the resolving spell).
    /// <see cref="Majik.Core.Cards.Card.WasKicked"/> mirrors the flag
    /// on the underlying card for resolve-body reads that don't have
    /// the spell reference handy.
    ///
    /// Defaults to <c>false</c> so hand-built test spells without an
    /// explicit stamp are treated as non-kicked casts.
    /// </summary>
    public bool WasKicked { get; set; }

    /// <summary>
    /// CR 702.32 — number of times Multikicker (or Kicker) was paid as this
    /// spell was cast. Mirrors <see cref="Majik.Core.Cards.Card.TimesKicked"/>
    /// on the resolving stack object so a resolution that scales on the kick
    /// count (Everflowing Chalice — "a charge counter for each time it was
    /// kicked", CR 702.32c) can read it off the spell handle. Plain Kicker
    /// tops out at 1; defaults to 0 (not kicked).
    /// </summary>
    public int TimesKicked { get; set; }

    /// <summary>
    /// CR 701.59 — the opponent who was promised this spell's gift
    /// (Bloomburrow "Gift" mechanic, e.g. Into the Flood Maw).
    /// Stamped by <see cref="Majik.Core.Game.SpellCastFlow"/> when the
    /// caster opts into the cast-time gift promise. Non-null means the
    /// spell was cast with a gift promised; the resolving effect should
    /// branch on the promise (see
    /// <see cref="Majik.Core.Cards.Card.HasGiftPromised"/> mirror flag
    /// for resolve-body reads that don't have the spell handy).
    /// </summary>
    public Player? GiftRecipient { get; set; }

    /// <summary>
    /// CR 701.5b — "an uncounterable spell can't be countered". Stamped
    /// <c>true</c> by <see cref="Majik.Core.Game.SpellCastFlow"/> when the
    /// resolving card carries a
    /// <see cref="Majik.Core.Abilities.KeywordAbility"/>("Uncounterable")
    /// marker (Emrakul, the Aeons Torn / Apocalypse Hydra cycle); read by
    /// <see cref="Majik.Core.CardData.OracleSpellBinder.RemoveFromStack"/>
    /// so a counter-spell targeting the spell becomes a no-op (the spell
    /// is not removed from the stack and resolves normally).
    ///
    /// Defaults to <c>false</c> so hand-built test spells without an
    /// explicit stamp behave as normal (counterable) casts.
    /// </summary>
    public bool CannotBeCountered { get; set; }

    /// <summary>
    /// CR 707.10 / 706.10a — "a copy of a spell". A copy is itself a spell
    /// placed on the stack (so it is a distinct <see cref="IStackObject"/>),
    /// but it has NO card in any zone — its <see cref="Card"/> is the snapshot
    /// of the copied spell's characteristics shared with the original. When a
    /// copy finishes resolving (or otherwise leaves the stack) it ceases to
    /// exist as a state-based action (CR 707.10c / CR 110.5g): it is NOT moved
    /// to a graveyard / battlefield. <see cref="Majik.Core.Services.StackResolver"/>
    /// reads this flag to skip the post-resolution zone move so a copy never
    /// drags the original card (which is still on the stack or already in
    /// another zone) anywhere — the original is left exactly where it was.
    ///
    /// Constructed by <see cref="Majik.Core.Services.SpellCopier"/>; defaults
    /// to <c>false</c> so a normally-cast spell resolves into a zone as usual.
    /// </summary>
    public bool IsCopy { get; set; }

    public int? ChosenX { get; init; }

    internal ValueObjects.ManaCost? CopiedManaValueBasis { get; init; }

    // Rule 707.10f–g. Capture at copy time, while the announced face is still on the stack.
    internal Majik.Core.Effects.CopyEffects.Snapshot? PermanentCopy { get; init; }
    internal Majik.Core.Events.ICardObservation? CopiedAppearance { get; init; }

    /// <summary>
    /// CR 702.34a / 702.133a — cast with flashback or jump-start: "exile this
    /// card instead of putting it anywhere else any time it would leave the
    /// stack". Stamped by SpellCastFlow; read by <see cref="SpellStackExit"/>.
    /// </summary>
    public bool ExileWhenLeavesStack { get; set; }

    /// <summary>
    /// CR 702.27a — the buyback cost was paid: as the spell resolves, its card
    /// goes to its owner's hand instead of the graveyard. Only on resolution:
    /// a countered buyback spell goes to the graveyard. Read by
    /// <see cref="SpellStackExit"/>.
    /// </summary>
    public bool ReturnToHandOnResolution { get; set; }

    /// <summary>
    /// CR 707.10a — the per-slot <see cref="Majik.Core.Players.Agents.TargetRequest"/>s
    /// that governed this spell's original target selection (CR 601.2c),
    /// retained on the stack object so a "copy a spell" effect can re-prompt the
    /// copier's controller for NEW targets for the copy ("you may choose new
    /// targets for the copy"). Each request carries the same legal-candidate
    /// pool / target filter the original cast used, so a retargeted
    /// copy is held to the same legality.
    ///
    /// <para>Stamped by <see cref="Majik.Core.Game.SpellCastFlow"/> from the
    /// resolved <see cref="Majik.Core.CardData.Definitions.SpellDefinition.TargetRequests"/>
    /// (and by hand on test spells). Read by
    /// <see cref="Majik.Core.Services.SpellCopier.PushCopyOfTopSpellAsync"/>;
    /// when <c>null</c> / empty (or no live agent is supplied), the copy keeps
    /// the original's chosen targets verbatim — the prior behaviour.</para>
    /// </summary>
    public IReadOnlyList<Majik.Core.Players.Agents.TargetRequest>? RetargetRequests { get; set; }

    /// <summary>
    /// CR 112.1 / 608.2h — the object the spell is: the card as it was put on the
    /// stack (<see cref="Majik.Core.Stack.Stack.Push"/>). A copy keeps its
    /// original's, whose choices it has (CR 707.10).
    /// </summary>
    public ObjectRef? SourceObject { get; internal set; }

    // The object the spell is, and the objects its targets are.
    IEnumerable<ObjectRef> IHoldsObjects.HeldObjects =>
        SourceObject is { } held ? _chosen.Objects.Prepend(held) : _chosen.Objects;

    /// <summary>This spell's targets in a simulated copy of the game, where
    /// <paramref name="copyOf"/> gives the copy's object for one of this
    /// game's: each is the same object there (CR 400.7).</summary>
    internal void CopyTargetsInto(Spell copy, Func<object, object> copyOf) =>
        copy._chosen.ReplaceWith(_chosen.AllHeld.Select(t => t.CopyFor(copyOf)));

    public Spell(ICard card, Player controller, IEnumerable<ITarget>? targets = null, IEnumerable<ICost>? costs = null, IEnumerable<IEffect>? effects = null)
    {
        if (card == null)
        {
            throw new ArgumentNullException(nameof(card));
        }

        if (controller == null)
        {
            throw new ArgumentNullException(nameof(controller));
        }

        Card = card;
        Controller = controller;
        // PLAN 08 — per-game deterministic id (portal's `stackId`). Reseeded
        // from the ambient DeterministicIdSource inside a game scope; falls back
        // to Guid.NewGuid() for scope-less direct construction.
        Id = Majik.Core.Game.DeterministicIdScope.NewId();
        Timestamp = DateTime.UtcNow;
        _resolutionState = ResolutionState.NotResolving();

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
    /// PLAN 01 — resolve the spell's effects (CR 608) on the async path.
    /// Builds a <see cref="ResolutionContext"/> from this spell's
    /// <see cref="Controller"/> + <see cref="ChosenTargets"/> (wrapped as a
    /// single target group to fit the list-of-lists shape) and the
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
            throw new InvalidOperationException("Spell is already resolving");
        }

        _resolutionState = ResolutionState.Resolving();

        _resolvingIn = game;
        // CR 608.2b — the targets as the objects they are now; an illegal one
        // is IllegalTarget, which no effect acts on.
        var current = SyncEffectsWithTargets();

        // Spell.ChosenTargets is a flat list (CR 601.2c); present it to the
        // resolution context as a single target group so async effects can
        // read ChosenTargets[0] uniformly with the ability paths.
        var chosen = current.Length > 0
            ? new IReadOnlyList<object>[] { current }
            : Array.Empty<IReadOnlyList<object>>();
        // CR 608 — surface the resolving spell's underlying card so resolution
        // effects can read per-cast state stamped at payment time, most notably
        // the mana-provenance colors-spent ledger (Card.PendingCastColors) that
        // gates Converge (Prismatic Ending / Bring to Light, CR 202.2).
        var rc = ResolutionContext.For(
            Controller, agent, game, chosen, ct, sourceCard: Card)
            with { SourceObject = SourceObject, ChosenX = ChosenX };

        // Resolution logic (Rule 608) — await each effect in order.
        foreach (var effect in _effects)
        {
            await effect.ExecuteAsync(rc).ConfigureAwait(false);
            await rc.AwaitReturnsAsync().ConfigureAwait(false);
        }

        ModalResolutionTrace.Resolved(Controller, ModalPlay);
        _resolutionState = ResolutionState.Resolved(DateTime.UtcNow);
    }

}

/// <summary>
/// Builds a spell's effects for its targets, one list per target slot
/// (CR 601.2c), using the choices and controller of <paramref name="owner"/>.
/// A copy (CR 707.10) gets the spell's own effects only:
/// the card's lifecycle clean-ups (alternative cost, buyback, kicker
/// sentinels) belong to the original, which is still to resolve.
/// </summary>
internal delegate IReadOnlyList<IEffect> SpellEffectBuilder(
    Spell owner, IReadOnlyList<IReadOnlyList<object>> slots);

/// <summary>
/// CR 608.2b — stands in for a target that became illegal when a spell's
/// effects are rebuilt at resolution: it is no card, player or spell, so no
/// effect acts on it ("the spell or ability doesn't perform any actions on it").
/// </summary>
public sealed class IllegalTarget
{
    public static readonly IllegalTarget Instance = new();
    private IllegalTarget() { }
    public override string ToString() => "(illegal target)";
}
