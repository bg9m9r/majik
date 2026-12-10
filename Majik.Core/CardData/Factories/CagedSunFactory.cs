using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Players;

namespace Majik.Core.CardData.Factories;

[CardName("Caged Sun")]
public static class CagedSunFactory
{
    public static Artifact Create(CardBuildContext context)
    {
        var card = Create(context.Owner);
        ChooseColorPermanentBinder.Bind(card, context.Services.Replacements);
        context.Services.Effects.Register(new ControllerCreatureAnthemEffect(card, 1, 1, includeSelf: true) { UsesChosenColor = true });
        return card;
    }

    public static Artifact Create(Player owner)
    {
        var card = new Artifact("Caged Sun", "{6}");
        card.SetOwner(owner);
        card.SetController(owner);
        ColorChoice.Declare(card);
        card.AddAbility(new ManaAddedAbility(card, owner));
        return card;
    }
}
