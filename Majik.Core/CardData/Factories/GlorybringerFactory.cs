using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.StateMachine;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Glorybringer (Amonkhet, {3}{R}{R}). Creature —
/// Dragon 4/4. Oracle text (verified against Scryfall):
///   "Flying, haste
///    You may exert this creature as it attacks. When you do, it deals 4
///    damage to target non-Dragon creature an opponent controls. (An
///    exerted creature won't untap during your next untap step.)"
///
/// The base shape (name, Creature, Dragon, {3}{R}{R}, 4/4) is materialised
/// from the embedded JSON definition (<c>glorybringer.json</c>) via
/// <see cref="CardDefinitionLoader.FromEmbeddedResource"/> +
/// <see cref="CardDefinitionFactory.Build"/>. The Flying/Haste keyword
/// markers and the exert attack trigger are layered on here — the JSON
/// <c>AbilityDefinition</c> schema doesn't yet express attack triggers,
/// the exert reflexive choice, or targeted damage (same posture as
/// <see cref="IntiSeneschalOfTheSunFactory"/>).
///
/// ## Implemented (v1)
///
/// - <b>4/4 Creature — Dragon at {3}{R}{R}</b>, owner/controller wired.
/// - <b>Flying (CR 702.9) + Haste (CR 702.10)</b> — keyword markers via
///   <see cref="KeywordAbility"/>, read by the combat/block subsystem the
///   same way <see cref="StormbreathDragonFactory"/> wires them.
/// - <b>Exert attack trigger (CR 702.139 + CR 508.1f + CR 603.1)</b> —
///   "You may exert this creature as it attacks. When you do, it deals 4
///   damage to target non-Dragon creature an opponent controls." Fires on
///   <see cref="AttackersDeclaredEvent"/> when Glorybringer's controller is
///   the attacking player AND Glorybringer is among the declared attackers
///   ("as it attacks", CR 508.1f / 702.139a). On resolve the controller may
///   exert it (a supplied <paramref name="mayExert"/> chooser decides;
///   otherwise the controller's agent is asked; with neither, it declines);
///   when the controller exerts:
///   <list type="number">
///     <item><description>CR 702.139c — the creature is registered with
///       <see cref="UntapStepRestrictions.MarkPermanentDoesNotUntap"/> so it
///       "won't untap during your next untap step." The rider lifts on the
///       controller's next <see cref="StepStateType.Untap"/> step when an
///       event bus is wired (mirrors <see cref="ArenaOfGloryFactory"/>'s exert
///       cleanup).</description></item>
///     <item><description>CR 603.12 reflexive "when you do" — a separate
///       triggered ability (<see cref="ReflexiveTrigger"/>) with Glorybringer
///       as its source, triggered only if Glorybringer was actually exerted.
///       Its "target non-Dragon creature an opponent controls" is chosen when
///       it is put on the stack; with no legal target it is removed
///       (CR 603.3d). On resolution Glorybringer deals 4 damage
///       (<see cref="Creature.TakeDamage"/>, CR 120.3) to it. Only on the
///       no-game direct-resolution path is the target taken from
///       <paramref name="opponentCreaturesResolver"/>'s pool (first non-Dragon
///       creature an opponent controls, CR 115.4).</description></item>
///   </list>
///
/// ## Wiring overloads
///
/// - <see cref="Create(Player)"/> — the dispatcher path. With no chooser the
///   exert choice goes to the controller's agent; with no agent it declines.
/// - <see cref="Create(Player, IEventBus?, TriggerManager?, Func{bool}?, Func{CombatState, IReadOnlyList{Creature}}?)"/>
///   — supplies runtime services (untap-skip cleanup bus, trigger manager,
///   the exert chooser, and the opponent-creature target pool resolver).
///
/// ## Deferred (v1 gaps)
///
/// - <b>Exert timing</b>: the exert choice is modelled as the attack
///   trigger's resolution rather than as part of declaring attackers
///   (CR 702.139a).
/// - <b>Exert as a first-class combat keyword</b>: the "may exert as it
///   attacks" choice + the untap-skip rider live inside this factory. No
///   shared Exert primitive is published on <see cref="Creature"/> for other
///   cards (e.g. "untapped creatures you control" payoffs) to read — same
///   posture as Arena of Glory's per-card exert.
/// </summary>
[CardName("Glorybringer")]
public static class GlorybringerFactory
{
    public const string CardName = "Glorybringer";
    public const string Slug = "glorybringer";
    public const int Power = 4;
    public const int Toughness = 4;

    /// <summary>CR 120.3 — damage dealt by the exert reflexive trigger.</summary>
    public const int ExertDamage = 4;

    /// <summary>
    /// Construct Glorybringer with no live wiring (the dispatcher path). With
    /// no chooser the exert choice goes to the controller's agent; with no
    /// agent it declines. This is the overload
    /// <see cref="NamedCardFactory"/> dispatches to.
    /// </summary>
    public static Creature Create(Player owner) =>
        Create(owner, eventBus: null, triggers: null, mayExert: null,
            opponentCreaturesResolver: null);

    /// <summary>
    /// Construct Glorybringer with optional runtime services.
    /// </summary>
    /// <param name="owner">Card owner / initial controller.</param>
    /// <param name="eventBus">When supplied, the exert "won't untap" rider
    /// clears on the controller's next <see cref="StepStateType.Untap"/>
    /// step (CR 702.139c / 514.2).</param>
    /// <param name="triggers">TriggerManager the exert attack trigger is
    /// registered with so it surfaces as pending. May be null.</param>
    /// <param name="mayExert">"You may exert this creature as it attacks"
    /// chooser. Returns true to exert. May be null — the controller's agent
    /// is asked, and with no agent it declines.</param>
    /// <param name="opponentCreaturesResolver">No-game direct-resolution path
    /// only: closure returning the candidate pool of opponent creatures for the
    /// reflexive damage, given the <see cref="Combat"/>. The factory filters
    /// this pool to non-Dragon creatures an opponent controls (CR 115.4) before
    /// picking the first. In a live game the target is chosen when the
    /// reflexive trigger is put on the stack.</param>
    public static Creature Create(
        Player owner,
        IEventBus? eventBus,
        TriggerManager? triggers,
        Func<bool>? mayExert = null,
        Func<Majik.Core.Combat.CombatState, IReadOnlyList<Creature>>? opponentCreaturesResolver = null)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Base shape from the embedded JSON definition (name, Creature,
        // Dragon, {3}{R}{R}, 4/4). No abilities in the JSON — the keyword
        // markers + exert trigger are layered on below.
        var definition = CardDefinitionLoader.FromEmbeddedResource(Slug);
        var card = (Creature)CardDefinitionFactory.Build(definition, owner);

        // CR 702.9 / 702.10 — Flying + Haste keyword markers.
        card.AddAbility(new KeywordAbility("Flying", card, owner));
        card.AddAbility(new KeywordAbility("Haste", card, owner));

        AddExertAttackTrigger(card, owner, eventBus, mayExert, opponentCreaturesResolver, triggers);

        return card;
    }

    // -----------------------------------------------------------------------
    // Exert attack trigger — "You may exert this creature as it attacks. When
    // you do, it deals 4 damage to target non-Dragon creature an opponent
    // controls." (CR 702.139 + CR 508.1f + CR 603.12.)
    // -----------------------------------------------------------------------
    private static void AddExertAttackTrigger(
        Creature card,
        Player owner,
        IEventBus? eventBus,
        Func<bool>? mayExert,
        Func<Majik.Core.Combat.CombatState, IReadOnlyList<Creature>>? opponentCreaturesResolver,
        TriggerManager? triggers)
    {
        // Capture the combat from the triggering event so the resolve body can
        // read the declared attackers (CR 603.2 — a triggered ability is
        // associated with the event that triggered it).
        Majik.Core.Combat.CombatState? capturedCombat = null;

        var condition = new EventTriggerCondition<AttackersDeclaredEvent>((e, _) =>
        {
            // "As it attacks" (CR 508.1f / 702.139a) — only when this card's
            // controller is the attacking player AND this card is among the
            // declared attackers.
            var controller = card.Controller ?? owner;
            if (!ReferenceEquals(e.Combat.AttackingPlayer, controller)) return false;
            if (!e.Combat.AttackingCreatures().Any(a => ReferenceEquals(a, card))) return false;
            capturedCombat = e.Combat;
            return true;
        });

        var exertEffect = new Effect(
            $"{CardName}: you may exert as it attacks; when you do, 4 damage to target non-Dragon opponent creature",
            async rc =>
            {
                var combat = capturedCombat;
                capturedCombat = null;
                await ResolveExertAsync(rc, combat, card, owner, ResolvingGame.EventBus(rc, eventBus), mayExert, opponentCreaturesResolver)
                    .ConfigureAwait(false);
            });

        var trigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: condition,
            effects: new IEffect[] { exertEffect },
            // CR 113.6 — the trigger functions only from the battlefield.
            activeZones: new[] { ZoneType.Battlefield });

        card.AddAbility(trigger);
        triggers?.RegisterTriggeredAbility(trigger);
    }

    private static async ValueTask ResolveExertAsync(
        ResolutionContext rc,
        Majik.Core.Combat.CombatState? combat,
        Creature card,
        Player owner,
        IEventBus? eventBus,
        Func<bool>? mayExert,
        Func<Majik.Core.Combat.CombatState, IReadOnlyList<Creature>>? opponentCreaturesResolver)
    {
        if (combat == null) return;
        var controller = card.Controller ?? owner;

        // "You may exert this creature as it attacks." CR 702.139a. A supplied
        // chooser is the decision; otherwise the agent is asked; with neither,
        // decline.
        if (mayExert is null && (rc.AgentFor(controller)) is null) return;

        await ReflexiveTrigger.WhenYouDoAsync(rc, controller, may: mayExert is null,
            question: "Exert Glorybringer? When you do, it deals 4 damage to target non-Dragon creature an opponent controls",
            intent: BotIntent.Removal,
            action: () =>
            {
                if (mayExert is not null && !mayExert()) return ValueTask.FromResult(false);

                // CR 702.139c — the exert rider: "this creature won't untap
                // during your next untap step." One-shot per-permanent skip
                // keyed by the card itself so a repeat exert is idempotent;
                // lifts on the controller's next Untap step when a bus is
                // available (mirrors Arena of Glory).
                UntapStepRestrictions.MarkPermanentDoesNotUntap(card, card);
                ScheduleNextUntapClear(card, controller, eventBus);
                return ValueTask.FromResult(true);
            },
            // CR 603.12 reflexive "when you do": deal 4 damage to target
            // non-Dragon creature an opponent controls.
            trigger: () => ReflexiveTrigger.Create(card, controller,
                "Glorybringer deals 4 damage to target non-Dragon creature an opponent controls",
                new IEffect[]
                {
                    Effect.WithContext("Glorybringer deals 4 damage to target non-Dragon creature an opponent controls", damageRc =>
                    {
                        // The chosen target; the resolver pool only on the
                        // no-game direct-resolution path (no targets chosen).
                        var target = (damageRc.ChosenTargets.Count > 0 && damageRc.ChosenTargets[0].Count > 0
                                ? damageRc.ChosenTargets[0][0] as Creature
                                : null)
                            ?? (damageRc.Game is null ? PickTarget(opponentCreaturesResolver?.Invoke(combat), controller) : null);
                        if (target == null) return; // a chosen target was re-checked for legality (CR 608.2b)

                        // CR 120.3 — Glorybringer deals 4 damage to the chosen creature,
                        // through the damage funnel (#3991).
                        Majik.Core.Primitives.Fx.DealDamageFrom(card, target, ExertDamage);
                    }),
                },
                new[] { NonDragonOpponentCreatureRequest(controller) })).ConfigureAwait(false);
    }

    /// <summary>CR 115.1 — "target non-Dragon creature an opponent controls".</summary>
    private static TargetRequest NonDragonOpponentCreatureRequest(Player controller) => new(
        Description: "Glorybringer deals 4 damage to target non-Dragon creature an opponent controls",
        MinTargets: 1,
        MaxTargets: 1,
        LegalCandidates: Array.Empty<object>(),
        Intent: BotIntent.Removal,
        CandidateGatherer: gameCtx => gameCtx.AllPlayers
            .SelectMany(p => p.Zones.Battlefield.GetCards())
            .Creatures()
            .Where(c => !c.HasSubtype(CardSubtype.Dragon) && !ReferenceEquals(c.Controller, controller))
            .Cast<object>()
            .ToList());

    private static Creature? PickTarget(IReadOnlyList<Creature>? pool, Player controller)
    {
        if (pool == null) return null;
        foreach (var c in pool)
        {
            if (c == null) continue;
            // "target non-Dragon creature an opponent controls" — CR 115.4.
            if (c.HasSubtype(CardSubtype.Dragon)) continue;
            if (ReferenceEquals(c.Controller, controller)) continue;
            return c;
        }
        return null;
    }

    private static void ScheduleNextUntapClear(Creature card, Player controller, IEventBus? eventBus)
    {
        if (eventBus == null) return;

        Action<StepStartedEvent>? handler = null;
        handler = (e) =>
        {
            if (e.StepType != StepStateType.Untap) return;
            if (!ReferenceEquals(e.Player, controller)) return;

            UntapStepRestrictions.RemoveAll(card);
            if (handler != null) eventBus.Unsubscribe(handler);
        };
        eventBus.Subscribe(handler);
    }
}
