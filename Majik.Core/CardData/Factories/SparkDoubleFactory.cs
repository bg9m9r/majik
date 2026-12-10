using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Spark Double — {3}{U}, Creature — Illusion 0/0. "You may have this creature
/// enter as a copy of a creature or planeswalker you control, except it enters
/// with an additional +1/+1 counter on it if it's a creature, it enters with an
/// additional loyalty counter on it if it's a planeswalker, and it isn't
/// legendary."
///
/// <para>The line is read from the card's text by
/// <see cref="EntersAsCopyBinder"/>; the factory builds the printed card.</para>
/// </summary>
[CardName("Spark Double")]
public static class SparkDoubleFactory
{
    public const string CardName = "Spark Double";

    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: CardName,
            manaCost: "{3}{U}",
            power: 0,
            toughness: 0,
            subtypes: new[] { CardSubtype.Illusion });

        card.SetOwner(owner);
        card.SetController(owner);
        return card;
    }
}
