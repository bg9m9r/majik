using Majik.Core.Cards;
using Majik.Core.Players;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Vesuva — Land. "You may have this land enter tapped as a copy of any land on
/// the battlefield."
///
/// <para>The line is read from the card's text by
/// <see cref="EntersAsCopyBinder"/>; the factory builds the printed card.</para>
/// </summary>
[CardName("Vesuva")]
public static class VesuvaFactory
{
    public const string CardName = "Vesuva";

    public static Land Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var land = new Land(CardName);
        land.SetOwner(owner);
        land.SetController(owner);
        return land;
    }
}
