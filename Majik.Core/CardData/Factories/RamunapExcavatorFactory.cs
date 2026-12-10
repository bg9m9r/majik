using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Ramunap Excavator (Hour of Devastation, {2}{G}).
///
/// Creature — Snake Cleric 2/3. Oracle text:
///   "You may play lands from your graveyard."
///
/// The same permission as <see cref="CrucibleOfWorldsFactory"/>: held while
/// Excavator is on the battlefield and listed by the priority offer.
/// </summary>
[CardName("Ramunap Excavator")]
public static class RamunapExcavatorFactory
{
    public const string CardName = "Ramunap Excavator";
    public const string PrintedManaCost = "{2}{G}";

    public const string StaticDescription =
        "You may play lands from your graveyard.";

    /// <summary>Build Ramunap Excavator.</summary>
    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: CardName,
            manaCost: PrintedManaCost,
            power: 2,
            toughness: 3,
            subtypes: new[] { CardSubtype.Snake, CardSubtype.Cleric });
        Permanent abilitySource = card;
        card.SetOwner(owner);
        card.SetController(owner);

        card.AddAbility(new StaticAbility(
            source: card,
            controller: owner,
            description: StaticDescription,
            isActiveCheck: () => abilitySource.Zone == ZoneType.Battlefield));

        ZonePlayPermissions.WhileOnBattlefield(card, new ZonePlayPermission
        {
            From = ZoneType.Graveyard,
            Lands = static _ => true,
        });

        return card;
    }
}
