using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Bloodghast (Zendikar, {1}{B}).
///
/// Creature — Vampire Spirit 2/1. Oracle text:
///   "Bloodghast can't block.
///    Landfall — Whenever a land enters the battlefield under your control,
///    you may return Bloodghast from your graveyard to the battlefield.
///    Bloodghast has haste as long as an opponent has 10 or less life."
///
/// ## Implemented (v1)
/// - 2/1 Vampire Spirit with mana cost {1}{B}, owner/controller assigned.
/// - <b>Can't block (CR 509.1b)</b> — a
///   <see cref="CombatRestriction.CannotBlock"/> restriction, made as
///   Bloodghast enters the battlefield and gone as it leaves (CR 611.3a).
/// - <b>Landfall trigger (CR 603.6d — graveyard-resident trigger)</b>:
///   watches <see cref="CardMovedEvent"/>; fires when a Land card enters
///   the battlefield under Bloodghast's controller's control (destination =
///   Battlefield, card has type Land, card's Controller is Bloodghast's
///   owner). Active only while Bloodghast is in its owner's Graveyard
///   (<c>activeZones = {Graveyard}</c>). On resolve it returns to the
///   battlefield if it is still there; "you may" is asked as the trigger
///   resolves (OptionalTriggerBinder).
/// - <b>Conditional haste (CR 611.3a, 702.10)</b> — haste while any opponent has
///   10 or less life, read on every layer pass, so it comes and goes with the
///   life totals.
///
/// ## Entry points
/// - <see cref="Create(CardBuildContext)"/> — what a game builds: everything.
/// - <see cref="Create(Player)"/> — the shape and the landfall trigger; the two
///   statics need a game.
/// </summary>
[CardName("Bloodghast")]
public static class BloodghastFactory
{
    public const string CardName = "Bloodghast";

    /// <summary>An opponent at this life total or less gives it haste.</summary>
    public const int HasteLifeThreshold = 10;

    /// <summary>Bloodghast as a game builds it.</summary>
    public static Creature Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var card = Create(ctx.Owner);
        Permanent source = card;
        var players = ctx.Services.Players;

        // "Bloodghast can't block." CR 509.1b, 611.3a.
        ctx.ContinuousEffectWhileOnBattlefield(card, () => RuleEffects.Cant(
            CombatRestriction.CannotBlock,
            target: source,
            untilEndOfTurn: false));

        // "Bloodghast has haste as long as an opponent has 10 or less life."
        ctx.ContinuousEffectWhileOnBattlefield(card, () => new ConditionalSelfKeywordEffect(
            source,
            "Haste",
            () => players().Any(p => !ReferenceEquals(p, source.Controller) && p.LifeTotal <= HasteLifeThreshold)));
        return card;
    }

    /// <summary>The printed shape and the landfall trigger, with no game to hold
    /// the statics.</summary>
    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: CardName,
            manaCost: "{B}{B}",
            power: 2,
            toughness: 1,
            subtypes: new[] { CardSubtype.Vampire, CardSubtype.Spirit });
        Permanent abilitySource = card;

        card.SetOwner(owner);
        card.SetController(owner);

        // ----------------------------------------------------------------
        // Landfall trigger — CR 603.1 / 603.6d.
        //   "Whenever a land enters the battlefield under your control, you
        //    may return Bloodghast from your graveyard to the battlefield."
        // Active only while Bloodghast is in its owner's Graveyard.
        // Fires on CardMovedEvent filtered to:
        //   - ToZone == Battlefield
        //   - card is a Land (CR 205.3f)
        //   - card.Controller == owner (entering under your control)
        //
        // Cast-marker note (CR 113.5 / CR 400.7): the printed return-trigger
        // does NOT itself care whether the triggering land was cast — any
        // land ETB triggers it. The reason the cast-marker primitive
        // matters for Bloodghast is the reverse direction: when Bloodghast
        // itself returns to the battlefield via this trigger, its
        // Card.WasCast remains false (it's a put-onto-battlefield path,
        // not a cast), so a future Containment Priest sitting opposite
        // would correctly exile the return. The clear-on-LTB in
        // ZoneService also means a previously-cast Bloodghast loses its
        // WasCast stamp on the way to the graveyard, so the subsequent
        // landfall return starts with a clean WasCast = false.
        // ----------------------------------------------------------------
        var returnEffect = new Effect(
            $"{CardName}: return from graveyard to battlefield (landfall trigger)",
            async ctx =>
            {
                var zoneServiceInPlay = ResolvingGame.Zones(ctx, null);
                // CR 603.6d — re-check zone at resolution. CR 603.5 — "you
                // may" is asked by the trigger itself as it resolves
                // (OptionalTriggerBinder, #4141); a no never reaches this body.
                if (!ctx.SourceIsStillThatCard(abilitySource, ZoneType.Graveyard)) return;
                if (!owner.Zones.Graveyard.GetCards().Contains(abilitySource)) return;

                if (zoneServiceInPlay != null)
                {
                    // ZoneService.MoveCard fires ETB triggers + replacements
                    // (CR 603.6a).
                    zoneServiceInPlay.MoveCard(abilitySource, ZoneType.Graveyard, ZoneType.Battlefield, owner);
                }
                else
                {
                    // Raw zone move — no ETB event published.
                    owner.Zones.Graveyard.RemoveCard(abilitySource);
                    owner.Zones.Battlefield.AddCard(abilitySource);
                    abilitySource.SetZone(ZoneType.Battlefield);
                    abilitySource.SetController(owner);
                }
            });

        var landfallTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: new EventTriggerCondition<CardMovedEvent>((e, _) =>
            {
                if (e.ToZone != ZoneType.Battlefield) return false;
                if (!e.Card.HasType(CardType.Land)) return false;
                // "under your control" — entering card's controller must be
                // Bloodghast's owner at the moment the event fires (CR 614.6
                // — controller is assessed on the live battlefield state after
                // the move completes).
                return ReferenceEquals(e.Card.Controller, owner);
            }),
            effects: new IEffect[] { returnEffect },
            activeZones: new[] { ZoneType.Graveyard });

        card.AddAbility(landfallTrigger);

        return card;
    }
}
