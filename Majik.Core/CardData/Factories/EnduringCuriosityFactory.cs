using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.Services;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Enduring Curiosity (Foundations, {2}{U}{U}).
/// Enchantment Creature — Cat Glimmer 4/3. Oracle text (verified against
/// Scryfall):
///   "Flash
///    Whenever a creature you control deals combat damage to a player, draw a card.
///    When Enduring Curiosity dies, if it was a creature, return it to the
///    battlefield under its owner's control. It's an enchantment. (It's not a
///    creature.)"
///
/// The base shape (name, Creature + Enchantment types, Cat + Glimmer subtypes,
/// {2}{U}{U}, 4/3) is materialised from the embedded JSON definition
/// (<c>enduring-curiosity.json</c>) via
/// <see cref="CardDefinitionLoader.FromEmbeddedResource"/> +
/// <see cref="CardDefinitionFactory.Build"/>. The JSON declares no abilities —
/// the Flash marker, the combat-damage draw trigger, and the dies → return-as-
/// enchantment trigger are layered on here (same JSON-backed-identity +
/// code-attached-behaviour posture as <see cref="GlissaSunslayerFactory"/> and
/// <see cref="OverlordOfTheBalemurkFactory"/>).
///
/// ## Implemented (v1)
///
/// - <b>Flash (CR 702.8)</b>: a <see cref="KeywordAbility"/> marker (same
///   marker-keyword posture used for the other parsed keywords on JSON-backed
///   creatures, e.g. first strike / deathtouch on
///   <see cref="GlissaSunslayerFactory"/>). The flash-cast-timing path itself
///   reads this marker.
///
/// - <b>"Whenever a creature you control deals combat damage to a player,
///   draw a card." (CR 510, CR 603.1)</b>: a <see cref="TriggeredAbility"/>
///   over <see cref="CombatDamageDealtEvent"/> whose predicate matches when
///   the damaging creature's controller is THIS card's controller and the
///   damage was dealt to a player (<see cref="CombatDamageDealtEvent.TargetPlayer"/>
///   non-null). Unlike <see cref="GlissaSunslayerFactory"/> (which keys off
///   <c>e.Source == self</c>), this keys off <c>e.Source.Controller ==
///   controller</c> — ANY creature the controller controls, including this
///   one, fires it. On resolution the controller draws one card
///   (<see cref="Fx.DrawCards"/>; empty library flags the player for the
///   state-based loss per CR 704.5b).
///
/// - <b>Dies → return as an enchantment (CR 603.4, 603.10a, 205.1a, 613.1d)</b>:
///   a <see cref="TriggeredAbility"/> over <see cref="Triggers.OnDiesAsACreature"/>,
///   which reads the type the card had as it left, with
///   <c>activeZones = {Battlefield, Graveyard}</c>. On resolution the card
///   returns under its owner's control and <see cref="TypeEffects.NotACreature"/>
///   is registered on the object it returned as: it ends when that object leaves
///   (CR 400.7), and a death as an enchantment returns nothing.
///
/// ## Deferred (v1 gaps)
///
/// - <b>Real Flash cast-timing</b> is supplied by the cast flow reading the
///   Flash marker; the factory only attaches the marker (same posture as the
///   other keyword markers on JSON-backed creatures).
/// </summary>
[CardName("Enduring Curiosity")]
public static class EnduringCuriosityFactory
{
    public const string CardName = "Enduring Curiosity";
    public const string Slug = "enduring-curiosity";

    /// <summary>Cards drawn per combat-damage-to-a-player trigger.</summary>
    public const int DrawCount = 1;

    /// <summary>
    /// Construct Enduring Curiosity with no live runtime services. The Flash
    /// marker + both triggers are attached for shape inspection. This is the
    /// overload <see cref="NamedCardFactory"/> dispatches to.
    /// </summary>
    public static Creature Create(Player owner) =>
        Create(owner, triggers: null, continuousEffects: null, zoneService: null);

    /// <summary>
    /// Construct Enduring Curiosity with optional runtime services.
    /// </summary>
    /// <param name="owner">Card owner / initial controller.</param>
    /// <param name="triggers">When supplied, both triggered abilities are
    /// registered so the matching events land them on the stack automatically.</param>
    /// <param name="continuousEffects">The layers service the returned card's
    /// "It's an enchantment" effect is registered on when no resolving game gives
    /// one.</param>
    /// <param name="zoneService">When supplied, the dies trigger's graveyard →
    /// battlefield return routes through <see cref="ZoneService.MoveCard"/> so
    /// ETB triggers fire (CR 603.6a); raw-zone fallback otherwise.</param>
    public static Creature Create(
        Player owner,
        TriggerManager? triggers,
        ContinuousEffectsService? continuousEffects,
        ZoneService? zoneService)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Base shape from the embedded JSON definition (name, Creature +
        // Enchantment types, Cat + Glimmer subtypes, {2}{U}{U}, 4/3). The JSON
        // carries no abilities — Flash + the two triggers are layered on below.
        var definition = CardDefinitionLoader.FromEmbeddedResource(Slug);
        var card = (Creature)CardDefinitionFactory.Build(definition, owner);
        Permanent abilitySource = card;

        // CR 702.8 — Flash. Marker keyword read by the cast-timing path.
        card.AddAbility(new KeywordAbility("Flash", card, owner));

        // ----------------------------------------------------------------
        // "Whenever a creature you control deals combat damage to a player,
        //  draw a card." (CR 510 / CR 603.1).
        // Predicate keys off the DAMAGING creature's controller (any of your
        // creatures, including this one) and a player target — NOT off this
        // source card. Controller is read live so a control-change re-points
        // the "you control" / "you draw" scope correctly (CR 109.5).
        // ----------------------------------------------------------------
        var drawTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: new EventTriggerCondition<CombatDamageDealtEvent>((e, _) =>
            {
                if (e.TargetPlayer == null) return false;
                var controller = abilitySource.Controller ?? owner;
                return ReferenceEquals(e.Source.Controller, controller);
            }),
            effects: new IEffect[]
            {
                Fx.Inline(
                    $"{CardName}: a creature you control hit a player — draw {DrawCount}",
                    () => { Fx.DrawCards(abilitySource.Controller ?? owner, DrawCount); }),
            },
            activeZones: new[] { ZoneType.Battlefield });
        card.AddAbility(drawTrigger);
        triggers?.RegisterTriggeredAbility(drawTrigger);

        // ----------------------------------------------------------------
        // "When Enduring Curiosity dies, if it was a creature, return it to
        //  the battlefield under its owner's control. It's an enchantment.
        //  (It's not a creature.)" (CR 603.6c / CR 700.4 / CR 701.20 /
        //  CR 205.2 / 613.1d).
        // ----------------------------------------------------------------
        var diesTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: Triggers.OnDiesAsACreature(card),
            effects: new IEffect[]
            {
                Majik.Core.Abilities.Effect.WithContext(
                    $"{CardName}: dies — if it was a creature, return it as a (non-creature) enchantment",
                    rc =>
                    {
                        if (rc.SourceIsStillThatCard(abilitySource, ZoneType.Graveyard))
                            ReturnAsEnchantment(abilitySource, ResolvingGame.Zones(rc, zoneService), ResolvingGame.Effects(rc, continuousEffects));
                    }),
            },
            activeZones: new[] { ZoneType.Battlefield, ZoneType.Graveyard });
        card.AddAbility(diesTrigger);
        triggers?.RegisterTriggeredAbility(diesTrigger);

        if (continuousEffects != null)
        {
            card.ActiveEffects = continuousEffects;
        }

        return card;
    }

    /// <summary>
    /// Resolve the dies trigger: if the card was a creature when it died,
    /// return it from the graveyard to the battlefield under its owner's
    /// control as an enchantment. Exposed for direct invocation by tests.
    /// </summary>
    /// <param name="card">The dead Enduring Curiosity (expected in the
    /// graveyard at resolution).</param>
    /// <param name="zoneService">Optional ZoneService for ETB-trigger-firing
    /// returns (CR 603.6a).</param>
    public static void ReturnAsEnchantment(
        Permanent card,
        ZoneService? zoneService,
        ContinuousEffectsService? effects)
    {
        ArgumentNullException.ThrowIfNull(card);

        // CR 608.2 — the card must still be in the graveyard at resolution
        // (a later effect could have moved it elsewhere).
        if (card.Zone != ZoneType.Graveyard) return;

        var owner = card.Owner;
        if (owner == null) return;

        // CR 701.20 — graveyard → battlefield under its owner's control.
        Fx.ReturnFromGraveyardToBattlefield(card, owner, zoneService);
        if (card.Zone != ZoneType.Battlefield) return;

        // CR 205.1a, 613.1d, 611.2a — "It's an enchantment. (It's not a
        // creature.)": an effect on the object it returned as, until it leaves.
        effects?.Register(TypeEffects.NotACreature(card));
    }
}
