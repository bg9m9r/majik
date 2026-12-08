using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Orcish Bowmasters (The Lord of the Rings: Tales
/// of Middle-earth, {1}{B}).
///
/// Creature — Orc Archer 1/1. Oracle text:
///   "Flash
///    When this creature enters and whenever an opponent draws a card
///    except the first one they draw in each of their draw steps, this
///    creature deals 1 damage to any target. Then amass Orcs 1."
///
/// ## v2 implementation — full ETB + opponent-draw trigger + Amass Orcs 1
///
/// The single printed line is modelled as TWO sibling
/// <see cref="TriggeredAbility"/> objects sharing one resolve effect:
/// the <see cref="TriggerManager"/>'s subscribe-by-EventType contract
/// requires one ability per event type. Both triggers feed the same
/// "1 damage + Amass Orcs 1" resolve body via a shared captured
/// "pending target" cell, so the printed-text semantics are preserved
/// without an "or" composite condition.
///
/// - 1/1 Orc Archer at {1}{B}. Subtypes Orc + Archer.
/// - <b>Flash</b> (CR 702.8) via <see cref="KeywordAbility"/> — same
///   wiring as Vendilion Clique / Containment Priest. Consumed by
///   <see cref="Majik.Core.Rules.TimingRules.CanCastAtInstantSpeed"/>.
/// - <b>ETB trigger</b> (CR 603.6a) wired via
///   <see cref="Triggers.OnEnterBattlefieldSelf"/> — captures the
///   firing opponent as the deterministic fallback target.
/// - <b>Opponent-draw trigger</b> over <see cref="CardDrawnEvent"/>
///   filtered to (player != controller) AND not the first card that
///   player draws in their own draw step (CR 504.1). That card is
///   tracked from <see cref="StepStartedEvent"/> and
///   <see cref="CardDrawnEvent"/> bus subscriptions, so it does not
///   depend on Bowmasters being on the battlefield when it is drawn.
/// - <b>Effect — 1 damage to any target + Amass Orcs 1</b>: composite
///   resolve body running:
///     a. Read agent-set target (any-target — creature OR player); fall
///        back to the captured "pending target" cell (firing opponent
///        for the draw trigger; controller for the ETB v1 dispatcher
///        path).
///     b. <see cref="Fx.DealDamageAny"/> (1 damage) — routes through
///        <see cref="Permanent.AddDamage"/> for creatures (CR 119.1c
///        marked damage stays until cleanup) or
///        <see cref="Player.LoseLife"/> for players (CR 119.3).
///     c. <see cref="AmassAction.AmassAsync"/> with subtype
///        <see cref="CardSubtype.Orc"/>, count = 1 (CR 701.47a — a 0/0
///        black Orc Army token if she controls no Army, then one +1/+1
///        counter on an Army she chooses, which becomes an Orc).
/// - <b>Single-arg dispatcher path</b> attaches Flash + both triggers
///   structurally (no bus → triggers never fire).
/// - <b>(owner, eventBus, triggers, zones) overload</b> registers both
///   triggers with the supplied <see cref="TriggerManager"/> AND
///   subscribes the free draw-step card tracking to
///   <see cref="StepStartedEvent"/> and <see cref="CardDrawnEvent"/>.
///
/// ## Deferred (v1 gaps)
/// - <b>Agent any-target prompt</b>: deterministic fallback picks the
///   firing opponent as the damage target. The
///   <see cref="TriggeredAbility.SetChosenTargets"/> path overrides
///   when an agent is wired (mirrors Snapcaster / Eternal Witness).
/// </summary>
[CardName("Orcish Bowmasters")]
public static class OrcishBowmastersFactory
{
    public const string CardName = "Orcish Bowmasters";
    public const string PrintedManaCost = "{1}{B}";
    public const int Power = 1;
    public const int Toughness = 1;

    /// <summary>#3654 stage 1 — the deck-build entry point: wired against
    /// the game's live services.</summary>
    public static Creature Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var s = ctx.Services;
        return Create(ctx.Owner, s.EventBus, s.Triggers, s.Zones);
    }

    /// <summary>
    /// Construct Orcish Bowmasters with no live bus / trigger-manager
    /// wiring — Flash + both triggers' shapes are attached, but the
    /// triggers never fire. Suitable for shape / dispatcher tests.
    /// </summary>
    public static Creature Create(Player owner) =>
        Create(owner, eventBus: null, triggers: null, zones: null);

    /// <summary>
    /// Construct Orcish Bowmasters with full bus + trigger-manager +
    /// optional <see cref="ZoneService"/> wiring. Both triggers are
    /// registered with the manager for bus-driven firing; the free
    /// draw-step card is tracked through bus subscriptions.
    /// </summary>
    internal static Creature Create(
        Player owner,
        IEventBus? eventBus,
        TriggerManager? triggers,
        ZoneService? zones)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: CardName,
            manaCost: PrintedManaCost,
            power: Power,
            toughness: Toughness,
            subtypes: new[] { CardSubtype.Orc, CardSubtype.Archer });

        card.SetOwner(owner);
        card.SetController(owner);

        // CR 702.8 — Flash. KeywordAbility marker; TimingRules reads.
        // #4130: in a game this marker is the one used. KeywordBinder skips a
        // keyword the factory already attached; without this line it binds the
        // same Flash from the card data, so the two are redundant, not two
        // Flashes. The marker stays so the factory-only build (unit tests,
        // the dispatcher shape) has Flash too.
        card.AddAbility(new KeywordAbility("Flash", card, owner));

        // CR 504.1 — the one free card: the first card the active player
        // draws in their own draw step. Tracked from the step and the draw
        // event themselves (bus subscriptions below), not by counting draws
        // while Bowmasters happens to be on the battlefield: a draw outside
        // the drawer's draw step always triggers, and a Bowmasters flashed in
        // after that first card still sees the next draw as a trigger.
        var step = (Step: (StepStateType?)null, Active: (Player?)null, FirstDraw: (ICard?)null);
        bool IsDrawStepFreeDraw(CardDrawnEvent e)
        {
            if (step.Step != StepStateType.Draw || !ReferenceEquals(e.Player, step.Active)) return false;
            step.FirstDraw ??= e.Card;
            return ReferenceEquals(step.FirstDraw, e.Card);
        }

        // Captured fallback damage target for the resolve body. Set by
        // the firing predicate (opponent for draw trigger, controller for
        // ETB), cleared by the resolve body. The agent-set ChosenTargets
        // overrides this fallback when present.
        var pendingTarget = new object?[] { null };

        // ----------------------------------------------------------------
        // Shared resolve effect — used by BOTH triggers below. Reads
        // agent-set ChosenTargets if present, else the captured
        // pendingTarget fallback. 1 damage + Amass Orcs 1.
        // ----------------------------------------------------------------
        IEffect BuildResolveEffect() => new Effect(
            $"{CardName}: 1 damage to any target, then Amass Orcs 1",
            async rc =>
            {
                // #4130 — the resolving trigger's own target, from its stack
                // object (CR 608.2b), never a sibling trigger's: the enters
                // trigger's target must not be reused by a later draw trigger.
                object? target = rc.ChosenTargets.Count > 0 && rc.ChosenTargets[0].Count > 0
                    ? rc.ChosenTargets[0][0]
                    : null;

                target ??= pendingTarget[0];
                pendingTarget[0] = null;
                if (target == null) return;

                // CR 119 — 1 damage to chosen target (creature or
                // player). Fx.DealDamageAny dispatches on type.
                Fx.DealDamageAny(target, 1);

                // CR 701.47 — Amass Orcs 1. Controller is Bowmasters'
                // CURRENT controller (read at resolve so a control
                // change between trigger + resolve is honoured).
                var controller = card.Controller ?? owner;
                await AmassAction.AmassAsync(controller, CardSubtype.Orc, count: 1, rc.AgentFor(controller), rc.Ct).ConfigureAwait(false);
            });

        // ----------------------------------------------------------------
        // ETB trigger — CR 603.6a. "When this creature enters, ..."
        // Captures the controller as the fallback target (no opponent
        // is "the firing player" of an ETB; the controller is the
        // default any-target).
        // ----------------------------------------------------------------
        var etbCondition = new EventTriggerCondition<CardMovedEvent>((e, _) =>
        {
            if (!ReferenceEquals(e.Card, card)) return false;
            if (e.ToZone != ZoneType.Battlefield) return false;
            pendingTarget[0] = card.Controller ?? owner;
            return true;
        });

        var etbTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: etbCondition,
            effects: new IEffect[] { BuildResolveEffect() },
            interveningIf: null,
            activeZones: new[] { ZoneType.Battlefield },
            targetRequests: new[]
            {
                new TargetRequest(
                    Description: "any target",
                    MinTargets: 1,
                    MaxTargets: 1,
                    LegalCandidates: Array.Empty<object>(),
                    Intent: BotIntent.Burn),
            });

        card.AddAbility(etbTrigger);
        triggers?.RegisterTriggeredAbility(etbTrigger);

        // ----------------------------------------------------------------
        // Opponent-draw trigger — CR 603.1.
        //   "Whenever an opponent draws a card except the first one they
        //    draw in each of their draw steps, ..."
        // Every draw but the free draw-step card triggers (see
        // IsDrawStepFreeDraw).
        // ----------------------------------------------------------------
        var drawCondition = new EventTriggerCondition<CardDrawnEvent>((e, _) =>
        {
            var drawer = e.Player;
            if (drawer == null) return false;
            if (ReferenceEquals(drawer, card.Controller ?? owner)) return false;

            if (IsDrawStepFreeDraw(e)) return false;

            pendingTarget[0] = drawer;
            return true;
        });

        var drawTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: drawCondition,
            effects: new IEffect[] { BuildResolveEffect() },
            interveningIf: null,
            activeZones: new[] { ZoneType.Battlefield },
            targetRequests: new[]
            {
                new TargetRequest(
                    Description: "any target",
                    MinTargets: 1,
                    MaxTargets: 1,
                    LegalCandidates: Array.Empty<object>(),
                    Intent: BotIntent.Burn),
            });

        card.AddAbility(drawTrigger);
        triggers?.RegisterTriggeredAbility(drawTrigger);

        // ----------------------------------------------------------------
        // CR 504.1 — each step's start records the step and its active
        // player, and the first card that player draws in their draw step
        // is recorded as it is drawn, whether or not Bowmasters is on the
        // battlefield then.
        // ----------------------------------------------------------------
        if (eventBus != null)
        {
            eventBus.Subscribe<StepStartedEvent>(e => step = (e.StepType, e.Player, null));
            eventBus.Subscribe<CardDrawnEvent>(e => IsDrawStepFreeDraw(e));
        }

        return card;
    }
}
