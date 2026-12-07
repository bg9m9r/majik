using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Zones;
using Majik.Core.Primitives;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Crackling Drake (Guilds of Ravnica, {U}{U}{R}{R}).
///
/// Creature — Drake, */4. Oracle text:
///   "Flying
///    Crackling Drake's power is equal to the total number of instant and
///    sorcery cards you own in exile and in your graveyard.
///    When this creature enters, draw a card."
///
/// ## Implementation
///
/// Three independent pieces, all expressible with existing engine primitives —
/// no new infrastructure:
///
/// 1. <b>Flying (CR 702.9)</b> — a <see cref="KeywordAbility"/> marker, read by
///    the combat block-restriction path (same shape as
///    <see cref="AzureDrakeFactory"/>).
///
/// CR 604.3 — the characteristic-defining ability is the card's own
/// (<see cref="CharacteristicPowerToughness"/>), declared in <c>Create</c>: it
/// works in every zone, and on the battlefield applies in layer 7a
/// (CR 613.4a).
///
///    "you own ... in your graveyard / in exile": cards in a player's
///    graveyard are always owned by that player (CR 404.2 — cards go to their
///    owner's graveyard). Exile is a shared zone but cards there retain an
///    owner; the closure scans the controller's own graveyard + exile views
///    and the helper additionally filters by <c>Owner == controller</c> as
///    belt-and-braces.
///
/// 3. <b>ETB draw (CR 603.6a)</b> — "When this creature enters, draw a card."
///    A <see cref="TriggeredAbility"/> firing on entering the battlefield that
///    draws one card for the controller; on an empty library it stamps the
///    CR 704.5b loss flag (same shape as <see cref="WallOfOmensFactory"/>).
/// </summary>
[CardName("Crackling Drake")]
public static class CracklingDrakeFactory
{
    public const string CardName = "Crackling Drake";
    public const string PrintedManaCost = "{U}{U}{R}{R}";

    /// <summary>Printed toughness — fixed, not characteristic-defining.</summary>
    public const int PrintedToughness = 4;

    /// <summary>Build the card, with its characteristic-defining ability.</summary>
    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Printed P/T = */4. Seed BasePower=0 (Layer 7a overwrites it on every
        // Compute); BaseToughness=4 is the real printed toughness.
        var card = new Creature(
            name: CardName,
            manaCost: PrintedManaCost,
            power: 0,
            toughness: PrintedToughness,
            subtypes: new[] { CardSubtype.Drake });

        card.SetOwner(owner);
        card.SetController(owner);

        // CR 702.9 — Flying marker. Block restrictions enforced by
        // CombatRules / CombatAbilities.
        card.AddAbility(new KeywordAbility("Flying", card, owner));

        // ---------------------------------------------------------------
        // ETB triggered ability — CR 603.6a.
        //   "When this creature enters, draw a card."
        // ---------------------------------------------------------------
        var etbEffect = new Effect(
            $"{CardName} — controller draws a card on ETB",
            () =>
            {
                var top = owner.Zones.Library.GetCards().FirstOrDefault();
                if (top == null)
                {
                    // CR 704.5b — empty library; SBA resolves loss on next pass.
                    owner.MarkTriedToDrawFromEmptyLibrary();
                    return;
                }

                // Move Library → Hand (CR 121.1).
                Fx.CompleteDraw(owner, top);
            });

        var etbTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: Triggers.OnEnterBattlefieldSelf(card),
            effects: new IEffect[] { etbEffect },
            activeZones: new[] { ZoneType.Battlefield });

        card.AddAbility(etbTrigger);

        // CR 604.3 — characteristic-defining ability: the card's own, in every zone.
        card.DefinePowerToughness(new CharacteristicPowerToughness(
            Power: ctx => CountInstantsAndSorceries(ctx.YourGraveyard.Concat(ctx.CardsYouOwnInExile), ctx.You)));

        return card;
    }

    /// <summary>
    /// Count instant + sorcery cards in <paramref name="cards"/> owned by
    /// <paramref name="owner"/> (CR 109.5 — "you" = controller; "you own"
    /// restricts to the controller's cards). Pure helper exposed for tests;
    /// mirrors the closure baked into the live
    /// <see cref="CharacteristicPowerToughness"/>.
    /// </summary>
    public static int CountInstantsAndSorceries(IEnumerable<ICard> cards, Player owner)
    {
        ArgumentNullException.ThrowIfNull(cards);
        ArgumentNullException.ThrowIfNull(owner);

        var count = 0;
        foreach (var card in cards)
        {
            if (!ReferenceEquals(card.Owner, owner)) continue;
            if (card.HasType(CardType.Instant) || card.HasType(CardType.Sorcery)) count++;
        }
        return count;
    }

    /// <summary>
    /// Compute Crackling Drake's CDA power for the supplied controller — the
    /// number of instant/sorcery cards the controller owns in their own
    /// graveyard + exile. Read fresh on every Layer 7a Compute (CR 613.2).
    /// </summary>
    private static int ComputePower(Player controller)
    {
        var owned = controller.Zones.Graveyard.GetCards()
            .Concat(controller.Zones.Exile.GetCards());
        return CountInstantsAndSorceries(owned, controller);
    }

}
