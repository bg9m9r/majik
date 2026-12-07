using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.CardData.MDFCs;
using Majik.Core.Players;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Ajani, Nacatl Pariah // Ajani, Nacatl Avenger (Modern
/// Horizons 3), {1}{W} Legendary Creature — Cat Warrior 1/2; back face
/// Legendary Planeswalker — Ajani.
///
/// ## Implemented
/// - The front face's cost, types and power/toughness.
/// - The face tracker with the back face's characteristics (CR 712.8e).
///
/// ## Not implemented
/// - The enters trigger (a Cat Warrior token) and "whenever one or more other
///   Cats you control die" (exile, then return transformed): #3685. Nothing
///   transforms this card until then.
/// - The back face's loyalty abilities: #4461.
/// </summary>
[CardName("Ajani, Nacatl Pariah")]
public static class AjaniNacatlPariahFactory
{
    public const string FrontName = "Ajani, Nacatl Pariah";
    public const string BackName = "Ajani, Nacatl Avenger";
    public const string FrontCost = "{1}{W}";

    public static Creature Create(Player owner)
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

        // CR 712 — the face tracker, front face up, with what the card is
        // while its back face is up (CR 712.8e): Ajani, Nacatl Avenger.
        card.MdfcState = new MdfcState(FrontName, BackName,
            new BackFaceCharacteristics(
                name: BackName,
                isCreature: false,
                power: 0,
                toughness: 0,
                types: new[] { CardType.Planeswalker },
                subtypes: new[] { CardSubtype.Ajani },
                supertypes: new[] { CardSupertype.Legendary },
                colors: new[] { Majik.Core.ValueObjects.ManaColor.Red, Majik.Core.ValueObjects.ManaColor.White },
                loyalty: 2));

        return card;
    }
}
