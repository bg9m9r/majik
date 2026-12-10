using Majik.Core.Abilities;
using Majik.Core.CardData.SpellTemplates;
using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.ValueObjects;

namespace Majik.Core.CardData.Factories;

[CardName("False Dawn")]
public static class FalseDawnFactory
{
    public static Sorcery Create(Player owner)
    {
        var card = new Sorcery("False Dawn", "{1}{W}");
        card.SetOwner(owner);
        card.SetController(owner);
        return card;
    }

    public static SpellDefinition Definition(SpellBindContext context) =>
        new(Modes: [], HasVariableX: false, TargetRequests: [],
            EffectFactory: static _ => [Effect.WithContext("Replace colored mana until end of turn and draw a card", static rc =>
            {
                var caster = (Player)rc.Controller!;
                ResolvingGame.Replacements(rc)?.Register(new ReplaceColoredMana(caster, ManaColor.White));
                Fx.DrawCards(caster, 1);
            })]);
}
