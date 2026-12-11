using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Urza's Tower (Antiquities — Urza Tron cycle).
///
/// Land — Urza's Tower. Oracle text:
///   (see TronLandHelper for the current Oracle text)
///
/// Same shape as <see cref="UrzasMineFactory"/>; only the printed
/// subtype differs (<see cref="CardSubtype.Tower"/>). The shared
/// conditional mana logic lives in <see cref="TronLandHelper"/>.
/// </summary>
[CardName("Urza's Tower")]
public static class UrzasTowerFactory
{
    /// <summary>
    /// Construct Urza's Tower owned and controlled by <paramref name="owner"/>.
    /// </summary>
    public static Land Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var land = new Land(
            "Urza's Tower",
            supertypes: null,
            subtypes: new[] { CardSubtype.Urzas, CardSubtype.Tower });
        Permanent abilitySource = land;
        land.SetOwner(owner);
        land.SetController(owner);

        land.AddAbility(new ManaAbility(
            source: land,
            controller: owner,
            manaGenerator: ManaRead.Battlefield(abilitySource, cards => TronLandHelper.ComputeManaAddition(cards, CardSubtype.Tower))));

        return land;
    }
}
