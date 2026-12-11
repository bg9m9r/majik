using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Layers;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.Targeting;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Kor Spiritdancer — {1}{W} Creature — Kor Wizard 0/2.
///   "This creature gets +2/+2 for each Aura attached to it.
///    Whenever you cast an Aura spell, you may draw a card."
/// </summary>
[CardName("Kor Spiritdancer")]
public static class KorSpiritdancerFactory
{
    public const string CardName = "Kor Spiritdancer";
    public const string Slug = "kor-spiritdancer";

    public static Creature Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var card = Create(ctx.Owner);
        ctx.ContinuousEffectWhileOnBattlefield(card, static card => PtEffects.ForEach(
            card,
            Quantity.Count(Selector.Permanents(ObjectFilter.Is(CardSubtype.Aura) & ObjectFilter.AttachedToSource)),
            power: 2, toughness: 2));
        return card;
    }

    /// <summary>The card with no game: the static ability applies to nothing.</summary>
    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var card = (Creature)CardDefinitionFactory.Build(CardDefinitionLoader.FromEmbeddedResource(Slug), owner);
        Permanent abilitySource = card;

        var cast = new EventTriggerCondition<SpellCastEvent>((e, _) =>
            ReferenceEquals(e.Spell.Controller, abilitySource.Controller ?? owner)
            && CurrentTypes.HasSubtype(e.Spell.Card, CardSubtype.Aura));

        // The "you may" is the trigger's, from the printed text (OptionalTriggerBinder).
        var draw = new Effect(
            $"{CardName}: draw a card (whenever you cast an Aura spell)",
            ctx =>
            {
                Fx.DrawCards(ctx.You(abilitySource), 1);
                return ValueTask.CompletedTask;
            });

        card.AddAbility(new TriggeredAbility(
            source: card,
            controller: owner,
            condition: cast,
            effects: new IEffect[] { draw },
            activeZones: new[] { ZoneType.Battlefield }));

        return card;
    }
}
