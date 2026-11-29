using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.CardData.MDFCs;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Services;
using Majik.Core.Tokens;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Ajani, Nacatl Pariah — the front face of a
/// transforming double-faced card (Modern Horizons 3, {1}{W}).
///
/// Legendary Creature — Cat Warrior, 1/2. Oracle text (front):
///   "When Ajani, Nacatl Pariah enters, create a 2/1 white Cat Warrior
///    creature token.
///    Whenever one or more other Cats you control die, you may exile Ajani,
///    Nacatl Pariah, then return him to the battlefield transformed under his
///    owner's control."
///
/// Back face (Ajani, Nacatl Avenger): Legendary Planeswalker — Ajani, red and
/// white, loyalty 3. Its loyalty abilities are not modelled here; the back
/// face carries its type, colours and loyalty (CR 711, 306.5b).
///
/// #3685 — the enters trigger and the Cat-death transform replace the old
/// end-step sacrifice trigger, which the card does not print. The token and
/// the exile-and-return go through the game's zone service, and the "may" is
/// asked of the controller's seat.
/// </summary>
[CardName("Ajani, Nacatl Pariah")]
public static class AjaniNacatlPariahFactory
{
    public const string FrontName = "Ajani, Nacatl Pariah";
    public const string BackName = "Ajani, Nacatl Avenger";
    public const string FrontCost = "{1}{W}";
    public const int BackLoyalty = 3;

    /// <summary>The dispatcher entry point. A game binds the card's triggers
    /// to its zone (CR 603.6), and the effects find the game's zone service
    /// through the controller.</summary>
    public static Creature Create(Player owner) => Create(owner, triggers: null, zones: null);

    internal static Creature Create(Player owner, TriggerManager? triggers, ZoneService? zones)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: FrontName,
            manaCost: FrontCost,
            power: 1,
            toughness: 2,
            supertypes: new[] { CardSupertype.Legendary }, // CR 205.4
            subtypes: new[] { CardSubtype.Cat, CardSubtype.Warrior });

        card.SetOwner(owner);
        card.SetController(owner);

        // CR 711 — the face tracker, with the planeswalker back face's
        // characteristics (CR 306.5b loyalty 3).
        card.MdfcState = new MdfcState(
            FrontName,
            BackName,
            new BackFaceCharacteristics(
                name: BackName,
                isCreature: false,
                power: 0,
                toughness: 0,
                types: new[] { CardType.Planeswalker },
                subtypes: new[] { CardSubtype.Ajani },
                supertypes: new[] { CardSupertype.Legendary },
                keywords: null,
                colors: new[] { ManaColor.Red, ManaColor.White },
                loyalty: BackLoyalty));

        bool FrontFaceUp() => card.MdfcState is { IsBackFace: false };

        // ---- "When Ajani, Nacatl Pariah enters, create a 2/1 white Cat
        // Warrior creature token." (CR 603.6a) ---------------------------
        var tokenEffect = new Effect(
            $"{FrontName}: create a 2/1 white Cat Warrior creature token",
            () =>
            {
                var controller = card.Controller ?? owner;
                // Through the zone service, so the token's entering is seen
                // (CR 111.1, 603.6a).
                TokenFactory.CreateOnBattlefield(
                    new TokenFactory.TokenSpec(
                        Name: "Cat Warrior",
                        Power: 2,
                        Toughness: 1,
                        Subtypes: new[] { CardSubtype.Cat, CardSubtype.Warrior },
                        Colors: new[] { ManaColor.White }),
                    controller,
                    zones ?? ZoneServiceRegistry.Get(controller));
            });
        var enters = new TriggeredAbility(
            source: card,
            controller: owner,
            // Only the front face has this ability: returning transformed
            // (CR 711.8) puts the back face onto the battlefield.
            condition: new EventTriggerCondition<CardMovedEvent>((e, _) =>
                ReferenceEquals(e.Card, card) && e.ToZone == ZoneType.Battlefield && FrontFaceUp()),
            effects: new IEffect[] { tokenEffect },
            activeZones: new[] { ZoneType.Battlefield });
        card.AddAbility(enters);
        triggers?.RegisterTriggeredAbility(enters);

        // ---- "Whenever one or more other Cats you control die, you may
        // exile Ajani, then return him to the battlefield transformed under
        // his owner's control." (CR 603.10a leaves-the-battlefield trigger,
        // CR 701.28, 711.8) ----------------------------------------------
        var catDied = new EventTriggerCondition<CardMovedEvent>((e, _) =>
            e.FromZone == ZoneType.Battlefield
            && e.ToZone == ZoneType.Graveyard
            && !ReferenceEquals(e.Card, card)
            && e.Card.HasType(CardType.Creature)
            && e.Card.HasSubtype(CardSubtype.Cat)
            && ReferenceEquals(e.LkiController ?? e.Card.Controller, card.Controller ?? owner)
            && FrontFaceUp());

        var transformEffect = new Effect(
            $"{FrontName}: you may exile him, then return him transformed",
            async ctx =>
            {
                // "One or more ... die" triggers once per event (CR 603.2c):
                // a second trigger from the same deaths finds him gone or
                // already transformed and does nothing.
                if (card.Zone != ZoneType.Battlefield || !FrontFaceUp()) return;
                var controller = card.Controller ?? owner;

                var agent = AgentRegistry.Get(controller);
                var yes = agent == null || await agent.ChooseYesNoAsync(ctx.Game,
                    $"Exile {FrontName}, then return him transformed?", FrontName, ctx.Ct).ConfigureAwait(false);
                if (!yes) return;

                var mover = zones ?? ZoneServiceRegistry.Get(controller);
                var cardOwner = card.Owner ?? owner;
                if (mover != null)
                {
                    mover.MoveCardTo(card, ZoneType.Exile, cardOwner);
                    if (card.Zone != ZoneType.Exile) return;
                    // CR 711.8 — it enters with its back face up.
                    card.MdfcState!.Transform();
                    mover.MoveCardTo(card, ZoneType.Battlefield, cardOwner);
                }
                else
                {
                    controller.Zones.Battlefield.RemoveCard(card);
                    card.MdfcState!.Transform();
                    cardOwner.Zones.Battlefield.AddCard(card);
                    card.ChangeController(cardOwner);
                    card.SetZone(ZoneType.Battlefield);
                }
            });
        var transform = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: catDied,
            effects: new IEffect[] { transformEffect },
            activeZones: new[] { ZoneType.Battlefield });
        card.AddAbility(transform);
        triggers?.RegisterTriggeredAbility(transform);

        return card;
    }
}
