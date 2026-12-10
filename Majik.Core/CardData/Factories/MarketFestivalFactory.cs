using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;

namespace Majik.Core.CardData.Factories;

[CardName("Market Festival")]
public static class MarketFestivalFactory
{
    public static Enchantment Create(Player owner)
    {
        var card = new Enchantment("Market Festival", "{3}{G}", subtypes: [CardSubtype.Aura]);
        card.SetOwner(owner);
        card.SetController(owner);
        card.AddAbility(new TriggeredManaAbility(card, owner, ManaTriggerEvent.TappedForMana,
            TriggeredManaAbility.AttachedLand, static (_, _) => TriggeredManaAbility.TwoOfAnyColors));
        return card;
    }
}
