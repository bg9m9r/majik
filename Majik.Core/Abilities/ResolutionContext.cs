using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;

namespace Majik.Core.Abilities;

/// <summary>
/// PLAN 01 — the live context handed to an <see cref="IEffect.ExecuteAsync"/>
/// call when a spell / activated ability / triggered ability resolves
/// (CR 608). The stack object constructs it at resolve time from its own
/// <see cref="Controller"/> + chosen targets and the resolver-supplied
/// <see cref="Agent"/> / <see cref="Game"/> / <see cref="Ct"/>.
///
/// <para>
/// <see cref="Agent"/> and <see cref="Game"/> are nullable to support the
/// context-free execution path (<see cref="Legacy"/>
/// and effects built from the legacy <c>Effect(string, Action)</c> ctor that
/// capture everything in a closure and never read the context). New async
/// effects that DO need the agent / live game should read them off this
/// record instead of reaching for <see cref="Players.Agents.AgentRegistry"/>
/// or a captured-null <see cref="GameContext"/>.
/// </para>
/// </summary>
public sealed record ResolutionContext(
    Player Controller,
    IPlayerAgent? Agent,
    GameContext? Game,
    IReadOnlyList<IReadOnlyList<object>> ChosenTargets,
    CancellationToken Ct = default)
{
    private static readonly IReadOnlyList<IReadOnlyList<object>> EmptyTargets =
        Array.Empty<IReadOnlyList<object>>();

    /// <summary>
    /// CR 608.2g — LAST-KNOWN-information snapshot of each chosen target slot's
    /// controller, captured at resolution START (before any effect mutates the
    /// game). Keyed by slot index; only slots whose [0] pick was a
    /// battlefield <see cref="Permanent"/> at resolution start are recorded
    /// (with that permanent's controller), so a target that left in response
    /// records nothing and any rider keyed on it fizzles (CR 608.2b).
    ///
    /// <para>
    /// This exists for SHARED-SLOT riders on the ABILITY path — the "its
    /// controller loses N life" half of a Vapor-Snag-style bounce, where the
    /// host (bounce) runs FIRST in printed order and moves the shared target
    /// off the battlefield, so a naive resolution-time controller read by the
    /// rider would see the post-bounce zone. Reading this snapshot is the
    /// ability-path analogue of the SPELL bridge's pre-host snapshot
    /// (<c>CardDefRuntime.BuildLoseLifeRiderSnapshot</c>). Players target
    /// themselves and need no snapshot.
    /// </para>
    /// </summary>
    public IReadOnlyDictionary<int, Player> SharedSlotControllers { get; private init; } =
        EmptySharedSlot;

    /// <summary>
    /// CR 603.3 — the "that player" / triggering player a TRIGGERED ability
    /// identified from its event as it matched (e.g. the caster of the spell
    /// that fired Ash Zealot's "Whenever a player casts a spell from a
    /// graveyard, this creature deals 3 damage to that player"). Carried from
    /// <see cref="TriggeredAbility.TriggeringPlayer"/> so an UNTARGETED resolve
    /// effect (<see cref="Majik.Core.CardData.Definitions.DealDamageToTriggeringPlayerEffectDef"/>)
    /// can punish the triggering player without a chosen <c>TargetRequest</c> —
    /// the declarative analogue of the hand-rolled boxed-closure idiom. Null on
    /// the spell / activated-ability paths (no triggering player) and when the
    /// trigger never identified one.
    /// </summary>
    public Player? TriggeringPlayer { get; init; }

    /// <summary>CR 603.3 — the object the resolving TRIGGERED ability's event
    /// named ("it gets -1/-0"), from
    /// <see cref="TriggeredAbility.TriggeringObject"/>; else null.</summary>
    public TriggeringObject? TriggeringObject { get; init; }

    /// <summary>CR 603.3, 115.10a — the spell or ability whose targets caused this firing.</summary>
    internal Stack.IStackObject? TargetingEntry { get; init; }

    /// <summary>CR 603.2 / 608.2h — the "that much" / "that many" of the
    /// resolving TRIGGERED ability's event, from
    /// <see cref="TriggeredAbility.TriggeringAmount"/>; else null.</summary>
    public int? TriggeringAmount { get; init; }

    /// <summary>CR 508.1b, 802.2a — the attack the resolving TRIGGERED
    /// ability's event named, from
    /// <see cref="TriggeredAbility.TriggeringAttack"/>; else null.</summary>
    public TriggeringAttack? TriggeringAttack { get; init; }

    /// <summary>
    /// CR 508.5, 802.2a — "defending player" for what is resolving: that of the
    /// attack it triggered on, else that of its source, the attacking creature
    /// the ability belongs to (the one it was attacking, once it has left
    /// combat). Null when neither is attacking.
    /// </summary>
    public Player? DefendingPlayer => TriggeringAttack?.DefendingPlayer
        ?? (SourceObject is { } self ? Majik.Core.Combat.CombatStatus.Of(Controller)?.DefendingPlayerOf(self) : null);

    /// <summary>
    /// #5274 — "you" for an effect that has no source card to ask: the
    /// resolving ability's controller (CR 109.5, 603.3a), or
    /// <paramref name="builtFor"/> when the context carries none (an effect run
    /// by hand). The shared builders read their player through this, never from
    /// the player they were built for.
    /// </summary>
    public Player YouOf(Player builtFor) => (Player?)Controller ?? builtFor;

    /// <summary>
    /// #4225 — "you" for an ability of <paramref name="source"/>: the
    /// resolving ability's controller (CR 603.3a). A context with no
    /// controller (<see cref="Legacy"/>, an effect run by hand) falls back to
    /// the source's controller, then its owner.
    /// </summary>
    public Player You(ICard source) =>
        (Player?)Controller ?? source.Controller ?? source.Owner
        ?? throw new InvalidOperationException($"{source.Name} has no controller or owner");

    /// <summary>
    /// CR 101.4 / 113.3 — the agent that answers a decision <paramref name="chooser"/>
    /// makes (#4134). <see cref="Agent"/> is the resolving controller's agent, so
    /// it answers only the controller's own decisions; another player's
    /// decision ("any opponent may", "its controller may") is asked of that
    /// player's own seat.
    /// </summary>
    public IPlayerAgent? AgentFor(Player chooser)
        => ReferenceEquals(chooser, Controller)
            ? Agent ?? Majik.Core.Decisions.PlayerDecisions.AgentOf(chooser)
            : Majik.Core.Decisions.PlayerDecisions.AgentOf(chooser);

    /// <summary>
    /// CR 101.4 — how this resolution asks a player a question: the decisions
    /// channel of the game it resolves in, which judges every answer. Who
    /// answers is who <see cref="AgentFor"/> names: the agent the resolution
    /// was handed answers its controller's decisions, and every other player
    /// is asked at their own seat. An effect run by hand, with no game, asks
    /// the same agents; a player with none takes the decision's fallback.
    /// </summary>
    public Majik.Core.Decisions.IDecisions Decisions
    {
        get
        {
            var channel = Controller?.Game?.Services.Decisions;
            Majik.Core.Decisions.IDecisions decisions = channel is null
                ? new Majik.Core.Decisions.AgentDecisions(AgentFor)
                : Agent is null ? channel : new Majik.Core.Decisions.AgentDecisions(HandedAgent, channel);
            return EntryTarget is { } entrant ? Services.EntryBatch.ForDecision(EntryBatch, decisions, entrant) : decisions;
        }
    }

    private IPlayerAgent? HandedAgent(Player chooser) => ReferenceEquals(chooser, Controller) ? Agent : null;

    internal Services.EntryBatch? EntryBatch { get; init; }
    internal ICard? EntryTarget { get; init; }
    internal bool IsAwaitedEntry => EntryTarget is not null;

    internal ValueTask AwaitReturnsAsync() =>
        Controller?.Game?.Services.Triggers.DrainReturnsAsync(this) ?? ValueTask.CompletedTask;

    /// <summary>
    /// <see cref="Decisions"/> when somebody answers for
    /// <paramref name="player"/>; else the seat <paramref name="otherwise"/>
    /// names (the agent a card was built with, a test seat). Null when nobody
    /// does: the effect then does what it does unasked, and no decision is
    /// recorded.
    /// </summary>
    internal Majik.Core.Decisions.IDecisions? DecisionsOf(Player player, IPlayerAgent? otherwise = null)
    {
        var decisions = Decisions;
        if (decisions.IsSeated(player)) return decisions;
        if (IsAwaitedEntry && player.Game is not null)
            throw new InvalidOperationException($"Awaited entry has no decision maker for {player.Name}.");
        return otherwise is null ? null : Majik.Core.Decisions.AgentDecisions.Of(otherwise);
    }

    /// <summary>
    /// This game and token as a resolution in which <paramref name="player"/>
    /// is "you", for an instruction another player carries out ("its
    /// controller may search their library"). The agent this resolution was
    /// handed goes along only if it is that player's.
    /// </summary>
    internal ResolutionContext AsYou(Player player) =>
        For(player, HandedAgent(player), Game, chosenTargets: null, Ct);

    /// <summary>
    /// CR 701.27f — how many times the source of the resolving ACTIVATED
    /// ability had transformed when the ability went on the stack
    /// (<see cref="ActivatedAbility.SourceTransformsWhenActivated"/>). Null on
    /// every other path and for a source with one face.
    /// </summary>
    public int? SourceTransformsWhenActivated { get; init; }

    internal int? SourceTransformsWhenTriggered { get; init; }

    /// <summary>
    /// CR 113.7a / 608.2h — the object of the source card the resolving spell or
    /// ability is about (<see cref="TriggeredAbility.SourceObject"/>,
    /// <see cref="ActivatedAbility.SourceObject"/>,
    /// <see cref="Majik.Core.Spells.Spell.SourceObject"/>). Null for an effect
    /// resolved outside the stack.
    /// </summary>
    public ObjectRef? SourceObject { get; init; }

    // CR 707.7: a pending ability keeps its own link even if the permanent changes again.
    internal Layers.Timestamp CopyEffect { get; init; }

    /// <summary>
    /// CR 106.3 — the source of mana this resolving spell or ability adds: the
    /// object it is about (<see cref="SourceObject"/>). An effect run outside
    /// the stack names <paramref name="known"/>, the card it belongs to, when
    /// it has one.
    /// </summary>
    public ObjectRef ManaSource(Card? known = null) =>
        SourceObject ?? known?.Ref ?? Source?.Ref ?? (SourceCard as Card)?.Ref ?? default;

    /// <summary>What the resolving activated ability's cost sacrificed; null for
    /// anything else.</summary>
    public Majik.Core.Costs.SacrificeRecord? CostSacrifice { get; init; }

    /// <summary>The attacking creature the resolving activated ability's cost
    /// returned to its owner's hand (ninjutsu, CR 702.49c); null for anything
    /// else.</summary>
    public Majik.Core.Costs.ReturnedAttacker? CostReturn { get; init; }

    /// <summary>
    /// CR 608.2h — <paramref name="card"/> as the object this resolution is
    /// about: live while it is still that object, otherwise its last known
    /// information, however often the card has moved since.
    /// </summary>
    public IObjectView SourceView(Card card) => ObjectViews.Of(card, SourceObject);

    /// <summary>CR 400.7 — <paramref name="card"/> is no longer the object this
    /// resolution is about: an instruction to do something to "it" does
    /// nothing to the new object.</summary>
    public bool SourceHasLeft(Card card) => HasLeft(card, SourceObject);

    // The one comparison of a source card with the object a spell or ability
    // names as its source.
    private static bool HasLeft(Card card, ObjectRef? source) =>
        source is { } named && named.CardId == card.Ref.CardId && named != card.Ref;

    /// <summary>
    /// CR 607.2a — the cards exiled with the object of <paramref name="source"/>
    /// this resolution is about, that are still in exile. Not those of a later
    /// object of the same card (CR 400.7).
    /// </summary>
    public IReadOnlyList<ICard> ExiledWith(Card source) => source.ExiledBy(source.ExilingObject(SourceObject), copyEffect: CopyEffect);

    /// <summary>CR 607.2a — that object of <paramref name="source"/> exiled
    /// <paramref name="exiled"/>, which is in exile now.</summary>
    public void RecordExiledWith(Card source, ICard exiled, bool imprinted = false) =>
        source.RecordExiledBy(source.ExilingObject(SourceObject), exiled, imprinted, CopyEffect);

    /// <summary><paramref name="exiled"/> is no longer on that object's list.</summary>
    internal void ForgetExiledWith(Card source, ICard exiled) =>
        source.ForgetExiledBy(source.ExilingObject(SourceObject), exiled, CopyEffect);

    /// <summary>
    /// CR 400.7, 608.2b — "this card" / "it" as a move out of a zone that is
    /// not the battlefield finds it: <paramref name="source"/> is in
    /// <paramref name="zone"/> and is still the card this ability means there.
    /// Ask it before moving the source from a graveyard, exile, a hand or a
    /// library: a card that has left is a new object, and the move does nothing.
    /// <para>The card an ability means is its <see cref="SourceObject"/>, or,
    /// for an ability that triggered on that object leaving (a "dies" or "put
    /// into a graveyard from the battlefield" ability) or whose cost moved it,
    /// the object it became then (CR 400.7e, 400.7j). With no object named (an
    /// effect run outside any stack object) only the zone is asked.</para>
    /// <para>For the battlefield, <see cref="SourceIsStillThatPermanent"/>.</para>
    /// </summary>
    public bool SourceIsStillThatCard(ICard source, ZoneType zone) => IsStillThatCard(source, SourceObject, zone);

    /// <summary><see cref="SourceIsStillThatCard"/> for "that card": the object
    /// the trigger event named (<see cref="TriggeringObject"/>).</summary>
    public bool TriggeringCardIsStillThatCard(ICard card, ZoneType zone) =>
        IsStillThatCard(card, TriggeringObject?.Object, zone);

    // A card changes zone with every new object, so the object named and the one
    // it became are the only two that can be meant, and the zone tells which.
    private static bool IsStillThatCard(ICard card, ObjectRef? named, ZoneType zone)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (card.Zone != zone) return false;
        if (named is not { } meant || card is not Card current || meant.CardId != current.Ref.CardId) return true;
        return current.Ref.Incarnation - meant.Incarnation is 0 or 1;
    }

    /// <summary>
    /// CR 400.7 / 610.3c — whether <paramref name="source"/> is still the
    /// permanent the resolving ability is about (<see cref="SourceObject"/>:
    /// the object that triggered, or whose ability was activated): on the
    /// battlefield, and not moved since (a permanent flickered in response is
    /// back as a new object). Without a named object (an ability resolved
    /// without triggering) only the zone is read.
    /// </summary>
    public bool SourceIsStillThatPermanent(ICard source) => IsStillThatPermanent(source, SourceObject);

    /// <summary><see cref="SourceIsStillThatPermanent"/> for an ability's
    /// <paramref name="sourceObject"/>, where no resolution context is at hand.</summary>
    internal static bool IsStillThatPermanent(ICard source, ObjectRef? sourceObject)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.Zone == ZoneType.Battlefield && !(source is Card card && HasLeft(card, sourceObject));
    }

    /// <summary>
    /// STAGE 1 (re-sourceable abilities) — the battlefield permanent that is
    /// the SOURCE of the resolving ability (CR 113.7 / 608.2g). Lets an effect
    /// read "its source" generically off the live context instead of capturing
    /// a specific permanent in a closure at authoring time. This is the
    /// context-side hook later stages use to migrate effect authoring so a
    /// re-sourced ability (e.g. an activated ability granted by Agatha's Soul
    /// Cauldron and re-homed to a bearer) affects the bearer rather than the
    /// originally-captured permanent.
    ///
    /// <para>
    /// Populated by <see cref="ActivatedAbility.ResolveAsync"/> and
    /// <see cref="TriggeredAbility.ResolveAsync"/> from the ability's own
    /// <c>Source</c> when it is a <see cref="Permanent"/>. Null on the spell
    /// path, the legacy synchronous path, and whenever the ability's source is
    /// not a <see cref="Permanent"/>.
    /// </para>
    /// </summary>
    public Permanent? Source { get; init; }

    /// <summary>
    /// SPELL path — the underlying <see cref="Card"/> of the resolving SPELL
    /// (CR 608, the stack object's card). This is the spell-side analogue of
    /// <see cref="Source"/> (which is the battlefield permanent for the
    /// ability paths): a sorcery / instant has no <see cref="Source"/>
    /// permanent, but its resolution effect may still need to read per-cast
    /// state stamped on the card at payment time — most importantly the
    /// mana-provenance ledger
    /// <see cref="Card.PendingCastColors"/> /
    /// <see cref="Card.PendingCastColorCounts"/> (CR 106.4 / CR 202.2 —
    /// "the number of colors of mana spent to cast this spell"), the
    /// Converge count that gates Prismatic Ending / Bring to Light.
    ///
    /// <para>
    /// Populated by <see cref="Majik.Core.Spells.Spell.ResolveAsync"/> from the
    /// resolving spell's <see cref="Majik.Core.Spells.Spell.Card"/>. Null on the
    /// ability paths (use <see cref="Source"/>), the legacy synchronous path,
    /// and any caller that resolves an effect without a spell frame.
    /// </para>
    /// </summary>
    public ICard? SourceCard { get; init; }

    /// <summary>
    /// GAP 2 — the X chosen for a variable-X ({X}-cost) ACTIVATED ability,
    /// threaded from <see cref="ActivatedAbility.ChosenX"/> by
    /// <see cref="ActivatedAbility.ResolveAsync"/>. Lets the resolution effect
    /// read the real chosen X (Steel Hellkite's destroy-mv-X sweep, Lair of the
    /// Hydra's X/X body, Tameshi's mv ≤ X reanimation) off the live context
    /// instead of a captured <c>Func&lt;int&gt;</c> closure that resolves to 0 on
    /// the production routed build. Null when no {X} was chosen (the spell path,
    /// the legacy sync path, non-X abilities); effects treat null as 0.
    /// </summary>
    public int? ChosenX { get; init; }

    /// <summary>
    /// CR 700.2d / CR 601.2b — the mode index(es) chosen for a MODAL triggered
    /// ability ("choose one —" / "choose two —"), threaded from
    /// <see cref="TriggeredAbility.ChosenModes"/> by
    /// <see cref="TriggeredAbility.ResolveAsync"/>. The engine prompts the
    /// controller's agent for the mode at STACK-ENTRY time (Rule 603.3, in
    /// <see cref="TriggerManager.PutPendingTriggersOnStackAsync"/>) and records
    /// it on the stack object the way <see cref="ChosenTargets"/> and
    /// <see cref="ChosenX"/> already are — so a modal ETB effect body reads the
    /// real agent-chosen mode off the live context instead of a factory-captured
    /// closure. This is the "true agent-driven mode prompt" the v1 modal-ETB
    /// factories (Knight of Autumn, Charming Prince) deferred.
    /// <para>
    /// Convenience accessor <see cref="ChosenMode"/> returns the first chosen
    /// mode (the "choose one" common case). Null when no mode was recorded (the
    /// spell path, the legacy sync path, a non-modal trigger, or the no-agent
    /// dispatcher path); effect bodies fall back to a factory default in that
    /// case.
    /// </para>
    /// </summary>
    public IReadOnlyList<int>? ChosenModes { get; init; }

    /// <summary>
    /// Convenience: the FIRST chosen mode index (CR 700.2d "choose one"), or
    /// null when no mode was recorded. See <see cref="ChosenModes"/>.
    /// </summary>
    public int? ChosenMode => ChosenModes is { Count: > 0 } m ? m[0] : (int?)null;

    /// <summary>
    /// CR 601.2d / CR 119.4 — the per-target damage split the controller's
    /// agent announced for a "deals N damage divided as you choose among …"
    /// TRIGGERED ability (Inferno Titan's enters-or-attacks trigger, Fury's
    /// ETB), threaded from <see cref="TriggeredAbility.ChosenDamageDivision"/>
    /// by <see cref="TriggeredAbility.ResolveAsync"/>. The engine prompts the
    /// controller's agent for the split at STACK-ENTRY time (Rule 603.3, in
    /// <see cref="TriggerManager.PutPendingTriggersOnStackAsync"/>) and records
    /// it on the stack object the way <see cref="ChosenTargets"/> /
    /// <see cref="ChosenModes"/> already are — so a divided-damage trigger
    /// effect deals the announced amounts (per chosen target) off the live
    /// context instead of a captured even-split closure. This is the
    /// triggered/activated-dispatch analogue of the spell path's
    /// <see cref="ChosenSpellParams.DamageDivision"/>.
    /// <para>
    /// Null on the spell path (use <see cref="ChosenSpellParams.DamageDivision"/>),
    /// the legacy sync path, a non-divided trigger, or the no-agent dispatcher
    /// path; effect bodies fall back to an even split in that case.
    /// </para>
    /// </summary>
    public IReadOnlyList<Game.DamageAllocation>? DamageDivision { get; init; }

    /// <summary>
    /// Non-null view of <see cref="DamageDivision"/> — empty when the resolving
    /// trigger announced no divided-damage split. See CR 601.2d.
    /// </summary>
    public IReadOnlyList<Game.DamageAllocation> DamageDivisionOrEmpty =>
        DamageDivision ?? Array.Empty<Game.DamageAllocation>();

    private static readonly IReadOnlyDictionary<int, Player> EmptySharedSlot =
        new Dictionary<int, Player>();

    /// <summary>
    /// Context for execution with no resolution frame — no controller,
    /// agent, game or chosen targets. Used by tests that run one effect
    /// and any caller that re-runs a self-contained effect without a
    /// live resolution frame (e.g. spell-copy, nested-effect composition).
    /// Effects built from the legacy <c>Action</c> ctor ignore the context
    /// entirely, so the null fields are never dereferenced on that path.
    /// </summary>
    public static ResolutionContext Legacy { get; } =
        new(Controller: null!, Agent: null, Game: null, ChosenTargets: EmptyTargets);

    /// <summary>
    /// Build a resolution context for a stack object resolving now, defaulting
    /// the chosen-targets list to empty when none were supplied.
    /// </summary>
    public static ResolutionContext For(
        Player controller,
        IPlayerAgent? agent,
        GameContext? game,
        IReadOnlyList<IReadOnlyList<object>>? chosenTargets,
        CancellationToken ct = default,
        Permanent? source = null,
        int? chosenX = null,
        ICard? sourceCard = null)
    {
        var targets = chosenTargets ?? EmptyTargets;
        return new(controller, agent, game, targets, ct)
        {
            SharedSlotControllers = SnapshotSharedSlotControllers(targets),
            Source = source,
            ChosenX = chosenX,
            SourceCard = sourceCard,
        };
    }

    /// <summary>CR 608.2g — capture each chosen slot's controller NOW (resolution
    /// start), while every still-legal targeted permanent is on the battlefield,
    /// so a shared-slot rider that resolves AFTER its host moved the target reads
    /// the pre-host controller. Only battlefield permanents are recorded.</summary>
    private static IReadOnlyDictionary<int, Player> SnapshotSharedSlotControllers(
        IReadOnlyList<IReadOnlyList<object>> targets)
    {
        Dictionary<int, Player>? snapshot = null;
        for (var i = 0; i < targets.Count; i++)
        {
            var slot = targets[i];
            if (slot.Count == 0) continue;
            if (slot[0] is Permanent permanent
                && permanent.Zone == ZoneType.Battlefield
                && permanent.Controller is { } controller)
            {
                (snapshot ??= new Dictionary<int, Player>())[i] = controller;
            }
        }
        return snapshot ?? EmptySharedSlot;
    }
}
