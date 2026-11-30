using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Events;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Endurance (Modern Horizons 2, {1}{G}{G}).
///
/// Creature — Elemental Incarnation 3/4. Oracle text:
///   "Flash
///    Reach
///    When this creature enters, up to one target player puts all the cards
///    from their graveyard on the bottom of their library in a random order.
///    Evoke—Exile a green card from your hand."
///
/// ## Implemented (v1)
/// - 3/4 Elemental Incarnation with Flash + Reach + Evoke keyword markers
///   (<see cref="KeywordAbility"/> entries attached inline for the
///   <see cref="NamedCardFactory"/> path; the data-driven load route gets
///   them via <see cref="Majik.Core.CardData.Parsing.KeywordBinder"/>).
/// - Evoke alt-cost (<see cref="Majik.Core.Costs.EvokeAlternativeCost"/>):
///   exile a green card from hand replaces the {1}{G}{G} mana cost
///   (CR 702.74 + CR 117.11).
/// - Evoke sacrifice trigger (<see cref="EvokeFactory"/>): "When this creature
///   enters, if its evoke cost was paid, sacrifice it" (CR 702.74b).
/// - ETB graveyard-to-library trigger: when Endurance enters the battlefield,
///   prompts for up to one target player (any player, including the
///   controller) and puts that player's graveyard on the bottom of their
///   library in a random order (#4132).
/// </summary>
[CardName("Endurance")]
public static class EnduranceFactory
{
    /// <summary>Construct Endurance owned and controlled by <paramref name="owner"/>.</summary>
    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: "Endurance",
            manaCost: "{1}{G}{G}",
            power: 3,
            toughness: 4,
            subtypes: new[] { CardSubtype.Elemental, CardSubtype.Incarnation });

        card.SetOwner(owner);
        card.SetController(owner);

        // ----------------------------------------------------------------
        // Keyword markers — CR 702.8 (Flash), CR 702.9 (Reach), CR 702.74
        // (Evoke). When this factory is used directly (test /
        // NamedCardFactory path) the markers aren't supplied by
        // KeywordBinder, so attach them inline for consistency with
        // SolitudeFactory / GriefFactory.
        // ----------------------------------------------------------------
        card.AddAbility(new KeywordAbility("Flash", card, owner));
        card.AddAbility(new KeywordAbility("Reach", card, owner));
        card.AddAbility(new KeywordAbility("Evoke", card, owner));

        // ----------------------------------------------------------------
        // Printed evoke sacrifice trigger (CR 702.74b).
        //   "When this creature enters, if its evoke cost was paid,
        //    sacrifice it."
        // Reuses the shared EvokeFactory helper — same wiring Solitude /
        // Grief / Fury / Subtlety use for the MH2 incarnation cycle.
        // ----------------------------------------------------------------
        card.AddAbility(EvokeFactory.Build(card));

        // ----------------------------------------------------------------
        // ETB graveyard-to-library trigger (CR 603.6a / CR 701.19c).
        // Declares a "target player" TargetRequest (any player — note this
        // is NOT "opponent" like Grief/Solitude; Endurance can be aimed at
        // its own controller to recycle their graveyard). The effect moves
        // every card in the target's graveyard into their library and
        // shuffles.
        // ----------------------------------------------------------------
        TriggeredAbility? shuffleTrigger = null;
        var shuffleCondition = new EventTriggerCondition<CardMovedEvent>(
            (e, _) => ReferenceEquals(e.Card, card) && e.ToZone == ZoneType.Battlefield);

        var shuffleEffect = new Effect(
            "Endurance — up to one target player puts their graveyard on the bottom of their library in a random order",
            () =>
            {
                if (shuffleTrigger == null) return;
                var chosen = shuffleTrigger.ChosenTargets;
                // "Up to one": no target chosen, nothing happens.
                if (chosen.Count == 0 || chosen[0].Count == 0) return;

                if (chosen[0][0] is not Player targetPlayer) return;

                // #4132 — the current Oracle text: every card from the target
                // player's graveyard goes on the bottom of their library in a
                // random order (CR 401.4); the rest of the library is not
                // shuffled. Snapshot the list before mutating the zone.
                var graveyardCards = targetPlayer.Zones.Graveyard.GetCards().ToList();
                Majik.Core.Random.GameRandomRegistry.Get(targetPlayer).Shuffle(graveyardCards);
                foreach (var c in graveyardCards)
                {
                    targetPlayer.Zones.Graveyard.RemoveCard(c);
                    targetPlayer.Zones.Library.AddCard(c); // AddCard appends to the bottom.
                    c.SetZone(ZoneType.Library);
                }
            });

        shuffleTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: shuffleCondition,
            effects: new[] { shuffleEffect },
            interveningIf: null,
            activeZones: new[] { ZoneType.Battlefield },
            targetRequests: new[]
            {
                new TargetRequest(
                    Description: "up to one target player",
                    MinTargets: 0,
                    MaxTargets: 1,
                    LegalCandidates: Array.Empty<object>()),
            });

        card.AddAbility(shuffleTrigger);

        return card;
    }
}
