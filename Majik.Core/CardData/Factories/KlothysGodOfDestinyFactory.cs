using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Decisions;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.Targeting;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Klothys, God of Destiny — {1}{R}{G} Legendary Enchantment Creature — God 4/5.
///   "Indestructible
///    As long as your devotion to red and green is less than seven, Klothys isn't a creature.
///    At the beginning of your first main phase, exile target card from a graveyard.
///    If it was a land card, add {R} or {G}. Otherwise, you gain 2 life and
///    Klothys deals 2 damage to each opponent."
///
/// The devotion line is a layer 4 effect (CR 613.1d, 700.5) while Klothys is on
/// the battlefield. The controller chooses the mana as the ability resolves
/// (CR 608.2d).
/// </summary>
[CardName("Klothys, God of Destiny")]
public static class KlothysGodOfDestinyFactory
{
    public const string CardName = "Klothys, God of Destiny";
    public const string Slug = "klothys-god-of-destiny";
    public const int DevotionThreshold = 7;
    public const int LifeGain = 2;
    public const int DamageToEachOpponent = 2;

    public static Creature Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var card = Create(ctx.Owner);
        ctx.ContinuousEffectWhileOnBattlefield(card, static card => TypeEffects.NotACreatureWhile(
            card, ObjectFilter.YourDevotionBelow(DevotionThreshold, ManaColor.Red, ManaColor.Green)));
        return card;
    }

    /// <summary>The card with no game: the devotion line applies to nothing.</summary>
    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var card = (Creature)CardDefinitionFactory.Build(CardDefinitionLoader.FromEmbeddedResource(Slug), owner);
        card.AddAbility(new KeywordAbility("Indestructible", card, owner));
        card.AddAbility(BuildMainPhaseTrigger(card, owner));
        return card;
    }

    private static TriggeredAbility BuildMainPhaseTrigger(Permanent card, Player owner)
    {
        TriggeredAbility? trigger = null;
        var effect = new Effect(
            $"{CardName}: exile target graveyard card; land -> add {{R}}/{{G}}, else gain {LifeGain} life + {DamageToEachOpponent} to each opponent",
            async ctx =>
            {
                var chosen = trigger?.ChosenTargets;
                if (chosen is not { Count: > 0 } || chosen[0].Count == 0) return;
                if (chosen[0][0] is not ICard { Zone: ZoneType.Graveyard } target) return;

                var wasLand = CurrentTypes.HasType(target, CardType.Land);
                await Fx.MoveToExileAsync(target, ctx).ConfigureAwait(false);
                var controller = ctx.You(card);

                if (wasLand)
                {
                    var mana = ctx.Decisions.IsSeated(controller)
                        ? await ctx.Decisions.ModeAsync(controller, ctx.Game, new[] { "Add {R}", "Add {G}" }, null, ctx.Ct)
                            .ConfigureAwait(false)
                        : 0;
                    Fx.AddMana(controller, mana == 1 ? "G" : "R", ctx.ManaSource(card));
                    return;
                }

                Fx.GainLife(controller, LifeGain);
                using var change = Fx.ChangeTogether(ctx);
                foreach (var opponent in ContextOpponents.Of(ctx, controller))
                {
                    Fx.DealDamageAny(opponent, DamageToEachOpponent, card);
                }
            });

        trigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: Triggers.OnStepBegin(owner, Majik.Core.StateMachine.StepStateType.PreCombatMain),
            effects: new IEffect[] { effect },
            activeZones: new[] { ZoneType.Battlefield },
            targetRequests: new[]
            {
                TargetRequest.For(TargetSpec.Target("target card from a graveyard"), BotIntent.Removal),
            });
        return trigger;
    }
}
