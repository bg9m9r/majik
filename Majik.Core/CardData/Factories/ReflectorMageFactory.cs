using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Rules;
using Majik.Core.Services;
using Majik.Core.Zones;
using Majik.Core.Targeting;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Reflector Mage (Oath of the Gatewatch,
/// Creature — Human Wizard {1}{W}{U} 2/3).
///
/// Oracle text:
///   "When Reflector Mage enters the battlefield, return target creature an
///    opponent controls to its owner's hand. That creature's owner can't cast
///    spells with the same name as that creature until your next turn."
///
/// ## Implemented (v1)
/// - 2/3 Creature — Human Wizard, mana cost {1}{W}{U}, owner/controller wired.
/// - ETB triggered ability (CR 603.6a) fired by <see cref="CardMovedEvent"/>
///   into <see cref="ZoneType.Battlefield"/>.
///   - TargetRequest declares 1..1 "target creature an opponent controls"
///     (LegalCandidates left for caller — v1 auto-picks the first supplied
///     target in ChosenTargets at resolution time).
///   - On resolution: target creature is bounced to its owner's hand via
///     <see cref="ZoneService.MoveCard"/> (Battlefield → Hand) when a
///     ZoneService is supplied, or via raw zone move as fallback.
///   - CR 608.2b: if the target is no longer on the battlefield at resolution,
///     the effect does nothing.
///
/// ## Implemented (v2)
/// - <b>Name restriction</b> — "That player can't cast spells with the
///   same name as that creature until your next turn" wired via
///   <see cref="CastingRestrictions.AddNamedCardBlockForPlayer"/> (the
///   new per-player name-block rail; distinct from the global
///   Meddling-Mage rail). The ban is keyed by the Reflector Mage instance
///   so a follow-up cleanup tears it down via
///   <see cref="CastingRestrictions.RemoveNamedCardBlock"/>. When an
///   <see cref="IEventBus"/> is supplied, the factory subscribes a
///   one-shot <see cref="TurnStartedEvent"/> handler that fires on the
///   controller's NEXT turn-start (CR 702 — "until your next turn")
///   and removes the ban. <see cref="ActionValidator"/> consults the
///   per-player rail and rejects banned casts (CR 601.3).
///
/// ## Overloads
/// - <see cref="Create(Player)"/> — card shape + ETB trigger attached for
///   shape inspection; no ZoneService wiring (raw zone-move fallback).
///   Suitable for shape tests and the <see cref="NamedCardFactory"/> dispatcher.
/// - <see cref="Create(Player, ZoneService, IEventBus, Majik.Core.Abilities.TriggerManager)"/>
///   — full wiring: ZoneService routes the bounce (CR 700.4 / 614 replacement
///   bus fires), eventBus receives CardMovedEvent for downstream triggers, and
///   TriggerManager evaluates ETB trigger so it fires automatically when the
///   card enters the battlefield. Use this overload from production game setup.
/// </summary>
[CardName("Reflector Mage")]
public static class ReflectorMageFactory
{
    public const string CardName = "Reflector Mage";
    public const string PrintedManaCost = "{1}{W}{U}";
    public const int Power = 2;
    public const int Toughness = 3;

    /// <summary>
    /// Construct Reflector Mage with the ETB trigger attached for shape
    /// inspection. No ZoneService wiring — bounce uses a raw zone move.
    /// Suitable for shape tests and the <see cref="NamedCardFactory"/> dispatcher.
    /// </summary>
    public static Creature Create(Player owner)
        => Create(owner, zoneService: null, eventBus: null, triggers: null);

    /// <summary>
    /// Construct a fully-wired Reflector Mage.
    ///
    /// When <paramref name="zoneService"/> is supplied, the bounce move is
    /// routed through <see cref="ZoneService.MoveCard"/> so the replacement
    /// bus fires and a <see cref="CardMovedEvent"/> is published for downstream
    /// ETB-trigger evaluation. When <paramref name="triggers"/> is supplied,
    /// the ETB TriggeredAbility is registered with the TriggerManager so it
    /// fires automatically via <see cref="CardMovedEvent"/> subscription.
    /// </summary>
    /// <param name="owner">Card owner / initial controller.</param>
    /// <param name="zoneService">Zone service for replacement-bus-aware moves.
    /// May be null — raw zone move is used as fallback.</param>
    /// <param name="eventBus">Event bus to publish <see cref="CardMovedEvent"/>
    /// on bounce. May be null — no event published on the raw-move path.</param>
    /// <param name="triggers">TriggerManager to register the ETB trigger
    /// against. May be null — trigger is attached to the card shape only
    /// (not subscribed for automatic firing).</param>
    public static Creature Create(
        Player owner,
        ZoneService? zoneService,
        IEventBus? eventBus,
        TriggerManager? triggers)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: CardName,
            manaCost: PrintedManaCost,
            power: Power,
            toughness: Toughness,
            subtypes: new[] { CardSubtype.Human, CardSubtype.Wizard });
        Permanent abilitySource = card;

        card.SetOwner(owner);
        card.SetController(owner);

        // --------------------------------------------------------------------
        // ETB triggered ability (CR 603.6a).
        // Condition: Reflector Mage itself enters the battlefield.
        // --------------------------------------------------------------------
        TriggeredAbility? etbTrigger = null;

        var etbCondition = new EventTriggerCondition<CardMovedEvent>(
            (e, _) => ReferenceEquals(e.Card, abilitySource) && e.ToZone == ZoneType.Battlefield);

        var etbEffect = new Effect(
            "Reflector Mage — bounce target creature an opponent controls to its owner's hand",
            async rc =>
            {
                var zoneServiceInPlay = ResolvingGame.Zones(rc, zoneService);
                var eventBusInPlay = ResolvingGame.EventBus(rc, eventBus);
                if (etbTrigger == null) return;

                var chosen = etbTrigger.ChosenTargets;
                if (chosen.Count == 0 || chosen[0].Count == 0) return;

                var raw = chosen[0][0];
                if (raw is not Permanent target) return;

                // CR 608.2b — if the target is no longer on the battlefield
                // at resolution, the ability does nothing.
                if (target.Zone != ZoneType.Battlefield) return;

                var targetOwner = target.Owner;
                if (targetOwner == null) return;

                // CR 608.2h: read the creature as it last existed before returning it.
                var bouncedNames = CardNames.Of(target);

                // CR 701.10 — return to owner's hand.
                if (zoneServiceInPlay != null)
                {
                    // Full path: replacement bus fires, CardMovedEvent published.
                    await zoneServiceInPlay.MoveCardAsync(target, ZoneType.Battlefield, ZoneType.Hand, rc).ConfigureAwait(false);
                }
                else
                {
                    // Raw fallback: direct zone manipulation (shape tests /
                    // dispatcher path with no ZoneService).
                    var fromController = target.Controller ?? targetOwner;
                    await Majik.Core.Primitives.Fx.BounceToHandAsync(target, rc).ConfigureAwait(false);
                }

                // CR 601.3 — per-player name restriction. "That player
                // can't cast spells with the same name as that creature
                // until your next turn." Wired via the per-player
                // named-card-block rail (distinct from the Meddling Mage
                // global rail). The card instance is the source-token so
                // the cleanup hook below tears it down with a single
                // RemoveNamedCardBlock call.
                if (bouncedNames.Count > 0)
                {
                    foreach (var name in bouncedNames)
                        CastingRestrictions.AddNamedCardBlockForPlayer(abilitySource, targetOwner, name);

                    // "Until your next turn" — schedule removal on the
                    // controller's next turn-start. v2 wiring: one-shot
                    // TurnStartedEvent subscription when an event bus was
                    // supplied. Reflector Mage resolves during the
                    // controller's CURRENT turn, so the TurnStartedEvent
                    // for that turn has already been published before this
                    // subscription. The first matching event the handler
                    // receives is therefore the controller's NEXT turn
                    // (CR 702 — "your next turn" reads as the controller's,
                    // not the affected player's).
                    if (eventBusInPlay != null)
                    {
                        var benController = rc.You(abilitySource);
                        Action<TurnStartedEvent>? handler = null;
                        handler = ev =>
                        {
                            if (!ReferenceEquals(ev.Player, benController)) return;
                            CastingRestrictions.RemoveNamedCardBlock(abilitySource);
                            if (handler != null) eventBusInPlay.Unsubscribe<TurnStartedEvent>(handler);
                        };
                        eventBusInPlay.Subscribe<TurnStartedEvent>(handler);
                    }
                }
            });

        etbTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: etbCondition,
            effects: new[] { etbEffect },
            interveningIf: null,
            activeZones: new[] { ZoneType.Battlefield },
            targetRequests: new[]
            {
                TargetRequest.For(
                    TargetSpec.Target("target creature an opponent controls"),
                    BotIntent.Bounce,
                    bringsItsPool: true),
            });

        card.AddAbility(etbTrigger);

        triggers?.RegisterTriggeredAbility(etbTrigger);

        return card;
    }
}
