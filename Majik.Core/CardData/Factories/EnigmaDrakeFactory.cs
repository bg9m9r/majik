using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Enigma Drake (Dragons of Tarkir, {1}{U}{R}).
///
/// Creature — Drake, */4. Oracle text:
///   "Flying
///    Enigma Drake's power is equal to the number of instant and sorcery
///    cards in your graveyard."
///
/// ## Implementation
///
/// Two independent pieces, both expressible with existing engine primitives —
/// no new infrastructure. Shape mirrors <see cref="CracklingDrakeFactory"/>,
/// differing in three ways:
///   (a) no ETB draw trigger — Enigma Drake has none;
///   (b) the CDA scans the controller's <em>graveyard only</em> (Crackling
///       Drake also scans exile);
///   (c) mana cost {1}{U}{R} and no color indicator.
///
/// 1. <b>Flying (CR 702.9)</b> — a <see cref="KeywordAbility"/> marker, read by
///    the combat block-restriction path.
///
/// CR 604.3 — the characteristic-defining ability is the card's own
/// (<see cref="CharacteristicPowerToughness"/>), declared in <c>Create</c>: it
/// works in every zone, and on the battlefield applies in layer 7a
/// (CR 613.4a).
///
///    "in your graveyard": cards in a player's graveyard are always owned by
///    that player (CR 404.2 — cards go to their owner's graveyard); the helper
///    additionally filters by <c>Owner == controller</c> as belt-and-braces
///    (CR 109.5 — "you" / "your" refer to the controller).
/// </summary>
[CardName("Enigma Drake")]
public static class EnigmaDrakeFactory
{
    public const string CardName = "Enigma Drake";
    public const string PrintedManaCost = "{1}{U}{R}";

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

        // CR 604.3 — characteristic-defining ability: the card's own, in every zone.
        card.DefinePowerToughness(new CharacteristicPowerToughness(
            Power: ctx => CountInstantsAndSorceries(ctx.YourGraveyard, ctx.You)));

        return card;
    }

    /// <summary>
    /// Count instant + sorcery cards in <paramref name="cards"/> owned by
    /// <paramref name="owner"/> (CR 109.5 — "you" = controller; "your
    /// graveyard" restricts to the controller's cards). Pure helper exposed for
    /// tests; mirrors the closure baked into the live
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
    /// Compute Enigma Drake's CDA power for the supplied controller — the
    /// number of instant/sorcery cards the controller owns in their own
    /// graveyard. Read fresh on every Layer 7a Compute (CR 613.2).
    /// </summary>
    private static int ComputePower(Player controller)
        => CountInstantsAndSorceries(controller.Zones.Graveyard.GetCards(), controller);

}
