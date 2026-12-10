using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Effects;
using Majik.Core.Primitives;

namespace Majik.Core.CardData.Factories;

[CardName("Overabundance")]
public static class OverabundanceFactory
{
    public static Enchantment Create(Player owner)
    {
        var card = new Enchantment("Overabundance", "{1}{R}{G}");
        card.SetOwner(owner);
        card.SetController(owner);
        card.AddAbility(new TriggeredManaAbility(card, owner, ManaTriggerEvent.TappedForMana,
            static (_, mana) => mana.Source is Permanent p && CurrentTypes.HasType(p, CardType.Land),
            static (_, mana) => TriggeredManaAbility.OneOfProduced(mana),
            rider: static (trigger, mana) =>
            {
                // CR 732.1: an ordinary damage rider is reversible. A replacement
                // may consume a shield or redirect damage to a permanent.
                var replacements = mana.Player.Game?.Services.Replacements;
                var reversible = replacements is null
                    || (replacements.Registered<DamageIntent>().Count == 0
                        && replacements.Registered<LifeLossIntent>().Count == 0
                        && replacements.Registered<LifeGainIntent>().Count == 0
                        && replacements.Registered<PlayerCounterAddIntent>().Count == 0);
                Fx.DealDamageFrom(trigger.Source, mana.Player, 1);
                return reversible;
            }));
        return card;
    }
}
