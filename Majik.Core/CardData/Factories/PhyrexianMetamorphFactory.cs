using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Phyrexian Metamorph — {3}{U/P}, Artifact Creature — Phyrexian Shapeshifter
/// 0/0. "You may have this creature enter as a copy of any artifact or creature
/// on the battlefield, except it's an artifact in addition to its other types."
///
/// <para>The line is read from the card's text by
/// <see cref="EntersAsCopyBinder"/>; the factory builds the printed card.</para>
/// </summary>
[CardName("Phyrexian Metamorph")]
public static class PhyrexianMetamorphFactory
{
    public const string CardName = "Phyrexian Metamorph";

    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: CardName,
            manaCost: "{3}{U/P}",
            power: 0,
            toughness: 0,
            subtypes: new[] { CardSubtype.Phyrexian, CardSubtype.Shapeshifter });
        card.AddCardType(CardType.Artifact);

        card.SetOwner(owner);
        card.SetController(owner);
        return card;
    }
}
