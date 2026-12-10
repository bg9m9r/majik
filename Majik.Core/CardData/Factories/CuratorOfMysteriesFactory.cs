using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Decisions;
using Majik.Core.Events;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Curator of Mysteries (Amonkhet, {2}{U}{U}).
///
/// Creature — Sphinx 4/4. Oracle text (Scryfall):
///   "Flying
///    Whenever you cycle or discard another card, scry 1.
///    Cycling {U} ({U}, Discard this card: Draw a card.)"
///
/// ## Implemented (v1)
///
/// - <b>Creature — Sphinx {2}{U}{U} 4/4</b>.
/// - <b>Flying</b> (CR 702.9) wired as a <see cref="KeywordAbility"/>
///   marker — consumed by
///   <see cref="Majik.Core.Combat.CombatAbilities.HasFlying"/>.
/// - <b>Cycling {U}</b> (CR 702.32) — routed through the shared
///   <see cref="CyclingFactory.Build"/> primitive with cycle cost
///   <see cref="ManaCostCost"/>("{U}"). The primitive attaches the
///   <see cref="ActivatedAbility"/> + a <see cref="KeywordAbility"/>
///   "Cycling" marker and on resolve publishes
///   <see cref="CardCycledEvent"/> for CR 702.32d subscribers.
/// - <b>"Whenever you cycle ... another card, scry 1" trigger</b>
///   (CR 603.1): wired as a <see cref="TriggeredAbility"/> over
///   <see cref="EventTriggerCondition{CardCycledEvent}"/> filtered to
///   <c>e.Player == card.Controller</c> AND <c>!ReferenceEquals(e.Card, card)</c>
///   (the "another card" gate — cycling Curator itself does NOT fire its
///   own trigger, matching the printed wording). On resolve invokes
///   <see cref="ScryAction"/> for N=1 — agent-driven partition when an
///   <see cref="IPlayerAgent"/> is registered, default-to-bottom fallback
///   otherwise (same shape as <see cref="PreordainFactory"/>'s scry leg).
///
/// - <b>"Whenever you ... discard another card, scry 1" trigger</b>
///   (CR 603.1): the discard leg, wired as a second
///   <see cref="TriggeredAbility"/> over
///   <see cref="EventTriggerCondition{DiscardedEvent}"/> gated to
///   <c>e.Player == card.Controller</c> ("you discard", CR 109.5) AND
///   <c>!ReferenceEquals(e.Card, card)</c> (the "another card" gate) — the
///   <c>DiscardedEvent</c> surface (CR 701.8) published by the central
///   discard chokepoint <see cref="Majik.Core.Primitives.Fx.DiscardCard"/>.
///   Same scry-1 resolve body + <c>activeZones = Battlefield</c> as the
///   cycle leg.
///
/// ## Wiring overloads
///
/// - <see cref="Create(Player)"/> — card shape only. Cycle-or-discard
///   trigger attached for shape inspection; cycling ability attached
///   with no event bus (shape-only — no CardCycledEvent publication).
/// - <see cref="Create(Player, TriggerManager?, IEventBus?)"/> — fully
///   wired. The cycle trigger is registered so CardCycledEvent
///   publications auto-queue it; cycling resolve publishes against the
///   supplied bus.
///
/// CR rule references: 205.3m (Sphinx subtype), 603.1 (triggered
/// ability), 701.20 (Scry 1), 702.9 (Flying), 702.32 (Cycling).
/// </summary>
[CardName("Curator of Mysteries")]
public static class CuratorOfMysteriesFactory
{
    public const string CardName = "Curator of Mysteries";
    public const string PrintedManaCost = "{2}{U}{U}";
    public const int Power = 4;
    public const int Toughness = 4;
    public const string CyclingCost = "{U}";
    public const int ScryAmount = 1;

    /// <summary>
    /// Construct Curator of Mysteries with no live wiring. Cycle trigger
    /// attached for shape inspection; cycling ability attached without
    /// an event bus (shape-only — no CardCycledEvent publication).
    /// </summary>
    public static Creature Create(Player owner) =>
        Create(owner, triggers: null, eventBus: null);

    /// <summary>
    /// Construct Curator of Mysteries. When <paramref name="triggers"/>
    /// is supplied the cycle trigger is registered so
    /// <see cref="CardCycledEvent"/> publications auto-queue it. When
    /// <paramref name="eventBus"/> is supplied the cycling resolve body
    /// publishes <see cref="CardCycledEvent"/> on resolve.
    /// </summary>
    public static Creature Create(
        Player owner,
        TriggerManager? triggers,
        IEventBus? eventBus)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: CardName,
            manaCost: PrintedManaCost,
            power: Power,
            toughness: Toughness,
            subtypes: new[] { CardSubtype.Sphinx });
        Permanent abilitySource = card;

        card.SetOwner(owner);
        card.SetController(owner);

        // ----------------------------------------------------------------
        // CR 702.9 — Flying. KeywordAbility marker consumed by
        // CombatAbilities.HasFlying.
        // ----------------------------------------------------------------
        card.AddAbility(new KeywordAbility("Flying", card, owner));

        // ----------------------------------------------------------------
        // "Whenever you cycle ... another card, scry 1." (CR 603.1)
        //
        // EventTriggerCondition<CardCycledEvent> gated to:
        //   1. e.Player == card.Controller — "you cycle" (CR 109.5).
        //   2. !ReferenceEquals(e.Card, card) — "another card" gate.
        //      Cycling Curator itself does NOT fire its own trigger.
        // ActiveZones = Battlefield so Curator in hand / library does
        // not fire the trigger (matches printed shape — abilities on
        // creature cards function from the battlefield only per
        // CR 113.6).
        //
        // Discard-half deferred — engine has no DiscardedEvent surface
        // today (see class doc). The cycle leg alone covers the Living
        // End / cycle-shell payoff role this card was printed for.
        // ----------------------------------------------------------------
        // Shared "scry 1" resolve body — fired by both the cycle leg and the
        // discard leg (a fresh Effect instance per leg so they are distinct
        // abilities). Agent-driven partition when an IPlayerAgent is
        // registered; default-to-bottom fallback otherwise.
        Effect NewScryEffect() => new(
            $"{CardName}: scry {ScryAmount}",
            async ctx =>
            {
                var controller = ctx.You(abilitySource);
                var peeked = ScryAction.Peek(controller, ScryAmount);
                if (ScryAction.NothingToSee(controller, ScryAmount, peeked)) return;

                ScryAction.ScryDecision decision;
                if (ctx.Decisions.IsSeated(controller))
                {
                    // TODO: drop sync-over-async once IEffect.Execute becomes async.
                    decision = await ctx.Decisions.ScryAsync(controller, ctx.Game, peeked).ConfigureAwait(false);
                }
                else
                {
                    // Pre-agent default: send to bottom (matches
                    // PreordainFactory / LibrarySpellFactory.ScryNSpell).
                    decision = new ScryAction.ScryDecision(
                        ToBottom: peeked.ToList(),
                        TopOrder: Array.Empty<ICard>());
                }
                ScryAction.Apply(controller, ScryAmount, decision);
            });

        var cycleCondition = new EventTriggerCondition<CardCycledEvent>(
            (e, _) =>
                ReferenceEquals(e.Player, abilitySource.Controller ?? owner)
                && !ReferenceEquals(e.Card, abilitySource));

        var cycleTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: cycleCondition,
            effects: new IEffect[] { NewScryEffect() },
            activeZones: new[] { ZoneType.Battlefield });

        card.AddAbility(cycleTrigger);
        triggers?.RegisterTriggeredAbility(cycleTrigger);

        // ----------------------------------------------------------------
        // "Whenever you ... discard another card, scry 1." (CR 603.1) — the
        // discard leg of the printed "cycle or discard another card" trigger,
        // now wired over the DiscardedEvent surface (CR 701.8). Gated
        // identically to the cycle leg:
        //   1. e.Player == controller — "you discard" (CR 109.5).
        //   2. !ReferenceEquals(e.Card, card) — the "another card" gate.
        // Same scry-1 resolve body + activeZones shape as the cycle leg.
        // ----------------------------------------------------------------
        var discardCondition = new EventTriggerCondition<DiscardedEvent>(
            (e, _) =>
                !e.ForCycling // CR 702.29d: a cycle is counted once, by the cycle leg
                && ReferenceEquals(e.Player, abilitySource.Controller ?? owner)
                && !ReferenceEquals(e.Card, abilitySource));

        var discardTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: discardCondition,
            effects: new IEffect[] { NewScryEffect() },
            activeZones: new[] { ZoneType.Battlefield });

        card.AddAbility(discardTrigger);
        triggers?.RegisterTriggeredAbility(discardTrigger);

        // ----------------------------------------------------------------
        // Cycling {U} — CR 702.32.
        // ----------------------------------------------------------------
        CyclingFactory.Build(card, new ManaCostCost(CyclingCost), eventBus);

        return card;
    }
}
