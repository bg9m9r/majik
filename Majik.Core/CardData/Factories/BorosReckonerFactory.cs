using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Targeting;

namespace Majik.Core.CardData.Factories;

/// <summary>Boros Reckoner, a 3/3 Minotaur Wizard with first strike and a damage-received trigger.</summary>
[CardName("Boros Reckoner")]
public static class BorosReckonerFactory
{
    public static Creature Create(Player owner) =>
        Create(owner, eventBus: null, triggers: null);

    public static Creature Create(Player owner, IEventBus? eventBus, TriggerManager? triggers)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: "Boros Reckoner",
            manaCost: "{R/W}{R/W}{R/W}",
            power: 3,
            toughness: 3,
            supertypes: null,
            subtypes: new[] { CardSubtype.Minotaur, CardSubtype.Wizard });
        card.SetOwner(owner);
        card.SetController(owner);
        card.AddAbility(new KeywordAbility("First strike", source: card, controller: owner));

        var trigger = new BorosReckonerTrigger(card, owner);
        card.AddAbility(trigger);
        triggers?.RegisterTriggeredAbility(trigger);

        return card;
    }
}

public sealed class BorosReckonerTrigger(ICard source, Player controller)
    : DamageReceivedTrigger(source, controller, TargetSpec.AnyTarget());
