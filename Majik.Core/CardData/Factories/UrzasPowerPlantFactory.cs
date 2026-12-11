using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Urza's Power Plant (Antiquities — Urza Tron
/// cycle).
///
/// The printed card name has a space ("Urza's Power Plant"); only the land
/// subtype is hyphenated ("Land — Urza's Power-Plant"). Registering the
/// <see cref="CardNameAttribute"/> under the space form is what lets a real
/// seed card dispatch here (the hyphen form never matched, so Tron could not
/// assemble in live games).
///
/// Land — Urza's Power-Plant. Oracle text:
///   (see TronLandHelper for the current Oracle text)
///
/// Same shape as <see cref="UrzasMineFactory"/>; only the printed
/// subtype differs (<see cref="CardSubtype.PowerPlant"/>). The shared
/// conditional mana logic lives in <see cref="TronLandHelper"/>.
/// </summary>
[CardName("Urza's Power Plant")]
public static class UrzasPowerPlantFactory
{
    /// <summary>
    /// Construct Urza's Power Plant owned and controlled by
    /// <paramref name="owner"/>.
    /// </summary>
    public static Land Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var land = new Land(
            "Urza's Power Plant",
            supertypes: null,
            subtypes: new[] { CardSubtype.Urzas, CardSubtype.PowerPlant });
        Permanent abilitySource = land;
        land.SetOwner(owner);
        land.SetController(owner);

        land.AddAbility(new ManaAbility(
            source: land,
            controller: owner,
            manaGenerator: ManaRead.Battlefield(abilitySource, cards => TronLandHelper.ComputeManaAddition(cards, CardSubtype.PowerPlant))));

        return land;
    }
}
