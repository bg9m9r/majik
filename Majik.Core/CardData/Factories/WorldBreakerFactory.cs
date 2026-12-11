using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.Zones;
using Majik.Core.Targeting;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for World Breaker (Battle for Zendikar, {6}{G}).
///
/// Creature — Eldrazi 5/7. Oracle text (Scryfall, verified):
///   "Reach
///    When this creature enters, exile target nonbasic land.
///    Whenever this creature attacks, exile target permanent that's one
///        or more colors."
///
/// ## Implemented (v1)
/// - 5/7 Creature — Eldrazi at {6}{G}.
/// - <b>Reach (CR 702.17)</b>: <see cref="KeywordAbility"/> marker —
///   <see cref="Majik.Core.Combat.CombatAbilities.HasReach"/> reads via
///   the same shape Endurance / Kraul Harpooner / Wrenn and Six use.
/// - <b>ETB trigger — "exile target nonbasic land" (CR 603.6a + CR
///   701.21)</b>: triggered ability over <see cref="CardMovedEvent"/>
///   filtered to self → battlefield (<see cref="Triggers.OnEnterBattlefieldSelf"/>).
///   1..1 "target nonbasic land" <see cref="TargetRequest"/> with a live
///   gatherer that walks every player's battlefield and yields any
///   <c>Land</c> that is NOT <see cref="CardSupertype.Basic"/>. On
///   resolution rechecks Land + !Basic + on-battlefield (CR 608.2b) and
///   exiles the target (Battlefield → Exile via
///   <see cref="ZoneService.MoveCard"/> when supplied; raw zone
///   manipulation otherwise — same Fulminator Mage / Wasteland posture).
/// - <b>Attack trigger — "exile target coloured permanent" (CR 508.1f +
///   CR 603.1 + CR 105 + CR 701.21)</b>: triggered ability over
///   <see cref="CreatureAttacksEvent"/> filtered via
///   <see cref="Triggers.OnAttackSelf"/>. 1..1 "target coloured
///   permanent" <see cref="TargetRequest"/> with a live gatherer that
///   yields permanents where
///   <see cref="CardColors.GetColors"/>.Count ≥ 1. Resolution rechecks
///   colour + on-battlefield (CR 608.2b) and exiles the target.
/// - The printed graveyard return ("{2}{C}, Sacrifice a land: …") is built
///   from the card's text by
///   <see cref="Majik.Core.Abilities.PrintedZoneAbilities"/>, not here.
/// </summary>
[CardName("World Breaker")]
public static class WorldBreakerFactory
{
    public const string CardName = "World Breaker";
    public const string PrintedManaCost = "{6}{G}";
    public const int Power = 5;
    public const int Toughness = 7;

    /// <summary>
    /// Construct World Breaker with no live wiring. ETB + attack triggers
    /// + graveyard-zone activation are attached for shape observability;
    /// exile moves use raw zone manipulation. Suitable for dispatcher /
    /// structural tests.
    /// </summary>
    public static Creature Create(Player owner) =>
        Create(owner, zones: null, triggers: null);

    /// <summary>
    /// Construct World Breaker with optional runtime services. When
    /// <paramref name="zones"/> is supplied, exile and return-to-hand
    /// moves route through <see cref="ZoneService.MoveCard"/> so
    /// <see cref="CardMovedEvent"/> publishes for any zone-change
    /// subscribers (Containment Priest, Tormod's Crypt, etc.). When
    /// <paramref name="triggers"/> is supplied, the ETB + attack triggers
    /// register with the bus so their events land them on the stack
    /// automatically (CR 603.2).
    /// </summary>
    public static Creature Create(
        Player owner,
        ZoneService? zones,
        TriggerManager? triggers)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: CardName,
            manaCost: PrintedManaCost,
            power: Power,
            toughness: Toughness,
            subtypes: new[] { CardSubtype.Eldrazi });

        card.SetOwner(owner);
        card.SetController(owner);

        // CR 702.17 — Reach. Keyword marker; CombatAbilities.HasReach
        // reads from the keyword set during attack/block validation.
        card.AddAbility(new KeywordAbility("Reach", card, owner));

        // CR 702.114a — Devoid: this card has no colour.
        card.SetDevoid(true);
        card.AddAbility(new KeywordAbility("Devoid", card, owner));

        // ----------------------------------------------------------------
        // ETB trigger — "When this creature enters, exile target nonbasic
        // land." CR 603.6a + CR 701.21.
        // ----------------------------------------------------------------
        TriggeredAbility? etbTrigger = null;
        var etbEffect = new Effect(
            $"{CardName}: exile target nonbasic land (ETB)",
            async rc =>
            {
                if (etbTrigger == null) return;
                var chosen = etbTrigger.ChosenTargets;
                if (chosen.Count == 0 || chosen[0].Count == 0) return;

                if (chosen[0][0] is not ICard target) return;

                // CR 608.2b — re-check at resolution.
                if (!target.HasType(CardType.Land)) return;
                if (target.HasSupertype(CardSupertype.Basic)) return;
                if (target.Zone != ZoneType.Battlefield) return;

                await ExileFromBattlefieldAsync(target, owner, ResolvingGame.Zones(rc, zones), rc).ConfigureAwait(false);
            });

        etbTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: Triggers.OnEnterBattlefieldSelf(card),
            effects: new IEffect[] { etbEffect },
            interveningIf: null,
            activeZones: new[] { ZoneType.Battlefield },
            targetRequests: new[]
            {
                TargetRequest.For(
                    TargetSpec.Matching(
                        "target nonbasic land",
                        static view => {
                            var pool = new List<object>();
                            foreach (var p in view.Game.AllPlayers)
                            {
                                foreach (var c in p.Zones.Battlefield.GetCards())
                                {
                                    if (c.HasType(CardType.Land)
                                        && !c.HasSupertype(CardSupertype.Basic))
                                    {
                                        pool.Add(c);
                                    }
                                }
                            }
                            return pool;
                        }),
                    BotIntent.Removal),
            });

        card.AddAbility(etbTrigger);
        triggers?.RegisterTriggeredAbility(etbTrigger);

        // ----------------------------------------------------------------
        // Attack trigger — "Whenever this creature attacks, exile target
        // permanent that's one or more colors." CR 508.1f + CR 105 + CR
        // 701.21.
        // ----------------------------------------------------------------
        TriggeredAbility? attackTrigger = null;
        var attackEffect = new Effect(
            $"{CardName}: exile target coloured permanent (attack)",
            async resolving =>
            {
                if (attackTrigger == null) return;
                var chosen = attackTrigger.ChosenTargets;
                if (chosen.Count == 0 || chosen[0].Count == 0) return;

                if (chosen[0][0] is not ICard target) return;

                // CR 608.2b — re-check colour + on-battlefield at
                // resolution.
                if (target.Zone != ZoneType.Battlefield) return;
                if (CardColors.GetColors(target).Count == 0) return;

                await ExileFromBattlefieldAsync(target, owner, ResolvingGame.Zones(resolving, zones), resolving).ConfigureAwait(false);
            });

        attackTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: Triggers.OnAttackSelf(card),
            effects: new IEffect[] { attackEffect },
            interveningIf: null,
            activeZones: new[] { ZoneType.Battlefield },
            targetRequests: new[]
            {
                TargetRequest.For(
                    TargetSpec.Matching(
                        "target permanent that's one or more colors",
                        static view => {
                            var pool = new List<object>();
                            foreach (var p in view.Game.AllPlayers)
                            {
                                foreach (var c in p.Zones.Battlefield.GetCards())
                                {
                                    if (CardColors.GetColors(c).Count >= 1)
                                    {
                                        pool.Add(c);
                                    }
                                }
                            }
                            return pool;
                        }),
                    BotIntent.Removal),
            });

        card.AddAbility(attackTrigger);
        triggers?.RegisterTriggeredAbility(attackTrigger);

        return card;
    }

    /// <summary>
    /// CR 701.21 — exile <paramref name="target"/> from the battlefield
    /// to its owner's exile zone. Routes through
    /// <see cref="ZoneService.MoveCard"/> when <paramref name="zones"/>
    /// is supplied so <see cref="CardMovedEvent"/> fires; raw zone
    /// manipulation otherwise (same shape Karn -3 / Ulamog ETB take).
    /// </summary>
    private static async ValueTask ExileFromBattlefieldAsync(ICard target, Player fallbackOwner, ZoneService? zones, ResolutionContext rc)
    {
        if (zones != null)
        {
            await zones.MoveCardAsync(target, ZoneType.Battlefield, ZoneType.Exile, rc).ConfigureAwait(false);
            return;
        }

        var holder = target.Controller ?? target.Owner;
        holder?.Zones.Battlefield.RemoveCard(target);
        var exileOwner = target.Owner ?? fallbackOwner;
        exileOwner.Zones.Exile.AddCard(target);
        target.SetZone(ZoneType.Exile);
    }
}
