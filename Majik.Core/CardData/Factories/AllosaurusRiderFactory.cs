using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Allosaurus Rider (Coldsnap, {5}{G}{G}).
///
/// Creature — Elf Warrior
/// Oracle text:
///   "You may exile two green cards from your hand rather than pay this
///    spell's mana cost.
///    Allosaurus Rider's power and toughness are each equal to 1 plus
///    the number of lands you control."
///
/// ## Implementation
///
/// ### Card identity
/// Elf Warrior, {5}{G}{G}, mana value 7. Green card. Printed P/T 1+*/1+*
/// (base 0/0 — Layer 7a CDA overwrites on every Compute).
///
/// ### Alternative cost (CR 117.11 / CR 701.21)
/// "Exile two green cards from your hand" — NO mana-value restriction,
/// just any two green cards. Callers supply
/// <see cref="Majik.Core.Costs.ExileTwoColoredCardsAlternativeCost"/>
/// with <see cref="ManaColor.Green"/> + two distinct green hand cards to
/// <see cref="SpellCastFlow.CastAsync"/>; the cost exiles both on
/// resolution.
///
/// CR 604.3 — the characteristic-defining ability is the card's own
/// (<see cref="CharacteristicPowerToughness"/>), declared in <c>Create</c>: it
/// works in every zone, and on the battlefield applies in layer 7a
/// (CR 613.4a).
/// </summary>
[CardName("Allosaurus Rider")]
public static class AllosaurusRiderFactory
{
    public const string CardName = "Allosaurus Rider";
    public const string PrintedManaCost = "{5}{G}{G}";

    /// <summary>Build the card, with its characteristic-defining ability.</summary>
    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Printed P/T = 1+*/1+* (CDA will overwrite when active).
        // CR 208.2c — printed value treated as 0 when CDA defines the value;
        // we use 0/0 as seed values since Layer 7a overwrites on every Compute.
        var card = new Creature(
            name: CardName,
            manaCost: PrintedManaCost,
            power: 0,
            toughness: 0,
            supertypes: Array.Empty<CardSupertype>(),
            subtypes: new[] { CardSubtype.Elf, CardSubtype.Warrior });

        card.SetOwner(owner);
        card.SetController(owner);

        // CR 604.3 — characteristic-defining ability: the card's own, in every zone.
        card.DefinePowerToughness(CharacteristicPowerToughness.Each(
            ctx => 1 + ctx.PermanentsYouControl(CardType.Land).Count()));

        return card;
    }

    /// <summary>
    /// Compute the number of lands the controller controls at compute time.
    /// Pure helper exposed for tests.
    /// </summary>
    public static int CountControllerLands(Creature rider)
    {
        ArgumentNullException.ThrowIfNull(rider);
        return rider.Controller?.Zones.Battlefield.GetCards()
            .Count(c => c.HasType(CardType.Land)) ?? 0;
    }

}
