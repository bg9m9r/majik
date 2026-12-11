using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Counters;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.Services;
using Majik.Core.Targeting;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Heartfire Hero — {R} Creature — Mouse Soldier 1/1.
///   "Valiant — Whenever this creature becomes the target of a spell or ability
///    you control for the first time each turn, put a +1/+1 counter on it.
///    When this creature dies, it deals damage equal to its power to each
///    opponent."
///
/// "The first time each turn" is of this object (CR 400.7):
/// <see cref="CardBuildContext.FlagForThisTurn(ICard)"/>. "Its power" is last
/// known information (CR 603.10a), and the Hero deals the damage.
/// </summary>
[CardName("Heartfire Hero")]
public static class HeartfireHeroFactory
{
    public const string CardName = "Heartfire Hero";
    public const string Slug = "heartfire-hero";

    public static Creature Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var card = Shape(ctx.Owner);
        Wire(card, ctx.Owner, ctx.FlagForThisTurn(card));
        return card;
    }

    /// <summary>The card with no game: nothing resets "this turn".</summary>
    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var card = Shape(owner);
        Wire(card, owner, new TurnFlag());
        return card;
    }

    private static Creature Shape(Player owner) =>
        (Creature)CardDefinitionFactory.Build(CardDefinitionLoader.FromEmbeddedResource(Slug), owner);

    private static void Wire(Creature card, Player owner, TurnFlag targetedThisTurn)
    {
        card.AddAbility(BuildValiant(card, owner, targetedThisTurn));
        card.AddAbility(BuildDies(card, owner));
    }

    private static TriggeredAbility BuildValiant(Permanent card, Player owner, TurnFlag targetedThisTurn)
    {
        var condition = new EventTriggerCondition<TargetsChosenEvent>((e, _) =>
        {
            // CR 109.5 — "a spell or ability you control" that targets this.
            if (targetedThisTurn.IsSet || !ReferenceEquals(e.StackObject.Controller, card.Controller)) return false;
            if (!e.Targets.Any(t => t is Target concrete && ReferenceEquals(concrete.TargetObject, card))) return false;
            targetedThisTurn.Set();
            return true;
        });

        var counter = Effect.WithContext(
            "Valiant — put a +1/+1 counter on this creature",
            rc =>
            {
                if (card.Zone != ZoneType.Battlefield) return;
                CountersService.Add(card, CounterType.PlusOnePlusOne, 1,
                    ResolvingGame.Replacements(rc, null), ResolvingGame.EventBus(rc, null));
            });

        return new TriggeredAbility(
            source: card,
            controller: owner,
            condition: condition,
            effects: new IEffect[] { counter },
            activeZones: new[] { ZoneType.Battlefield });
    }

    private static TriggeredAbility BuildDies(Permanent card, Player owner)
    {
        var condition = new EventTriggerCondition<CardMovedEvent>((e, _) =>
            e.FromZone == ZoneType.Battlefield && e.ToZone == ZoneType.Graveyard
            && ReferenceEquals(e.DepartedCard, card));

        var damage = new Effect(
            $"{CardName} dies: deal damage equal to its power to each opponent",
            ctx =>
            {
                var power = ctx.SourceView(card).Power;
                if (power <= 0) return ValueTask.CompletedTask;
                using (Fx.ChangeTogether(ctx))
                {
                    foreach (var opponent in ContextOpponents.Of(ctx, ctx.You(card)))
                    {
                        Fx.DealDamageAny(opponent, power, card);
                    }
                }
                return ValueTask.CompletedTask;
            });

        return new TriggeredAbility(
            source: card,
            controller: owner,
            condition: condition,
            effects: new IEffect[] { damage },
            activeZones: new[] { ZoneType.Battlefield, ZoneType.Graveyard });
    }
}
