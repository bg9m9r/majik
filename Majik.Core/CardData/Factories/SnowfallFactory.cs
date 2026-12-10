using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Mana;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.CardData.Factories;

[CardName("Snowfall")]
public static class SnowfallFactory
{
    private static readonly IReadOnlyList<ManaCost> IslandOutputs = [ManaCost.Zero, ManaCost.Parse("{U}")];
    private static readonly IReadOnlyList<ManaCost> SnowIslandOutputs = [.. IslandOutputs, ManaCost.Parse("{U}{U}")];

    public static Enchantment Create(Player owner)
    {
        var card = new Enchantment("Snowfall", "{2}{U}");
        card.SetOwner(owner);
        card.SetController(owner);
        card.AddAbility(new TriggeredManaAbility(card, owner, ManaTriggerEvent.TappedForMana,
            static (_, production) => production.Source is Permanent land
                && CurrentTypes.HasType(land, CardType.Land) && CurrentTypes.HasSubtype(land, CardSubtype.Island),
            static (_, production) => production.Source is Permanent land && land.HasSupertype(CardSupertype.Snow)
                ? SnowIslandOutputs : IslandOutputs,
            restriction: SpendRestriction.CumulativeUpkeepOnly));
        return card;
    }
}
