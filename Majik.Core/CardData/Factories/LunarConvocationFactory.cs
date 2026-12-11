using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.Services;
using Majik.Core.StateMachine;
using Majik.Core.Tokens;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Lunar Convocation — {W}{B} Enchantment.
///   "At the beginning of your end step, if you gained life this turn, each opponent loses 1 life.
///    At the beginning of your end step, if you gained and lost life this turn, create a 1/1 black Bat creature token with flying.
///    {1}{B}, Pay 2 life: Draw a card."
///
/// Both conditions are intervening "if" clauses (CR 603.4) on the player's own
/// tallies of the turn, so life gained before the enchantment arrived counts.
/// </summary>
[CardName("Lunar Convocation")]
public static class LunarConvocationFactory
{
    public const string CardName = "Lunar Convocation";
    public const string Slug = "lunar-convocation";

    /// <summary>Mana portion of the pay-life draw activated ability.</summary>
    public const string DrawManaCost = "{1}{B}";

    /// <summary>Life paid for the draw activated ability (CR 118.8 / 119.4).</summary>
    public const int DrawLifeCost = 2;

    /// <summary>Life each opponent loses on the first end-step trigger.</summary>
    public const int DrainAmount = 1;

    public static Enchantment Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var definition = CardDefinitionLoader.FromEmbeddedResource(Slug);
        var card = (Enchantment)CardDefinitionFactory.Build(definition, owner);
        Permanent abilitySource = card;

        bool GainedLife(TriggeredAbility fired) => (fired.SourceController() ?? owner).LifeGainedThisTurn > 0;

        var drainEffect = new Effect(
            $"{CardName}: each opponent loses {DrainAmount} life if you gained life this turn",
            ctx =>
            {
                var controller = ctx.You(abilitySource);

                using (Fx.ChangeTogether(ctx))
                {
                    foreach (var opp in ContextOpponents.Of(ctx, controller))
                    {
                        Fx.LoseLife(opp, DrainAmount);
                    }
                }
                return ValueTask.CompletedTask;
            });

        var drainTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: Triggers.OnStepBegin(owner, StepStateType.End),
            effects: new IEffect[] { drainEffect },
            activeZones: new[] { ZoneType.Battlefield },
            interveningIfFor: GainedLife);
        card.AddAbility(drainTrigger);

        // ----------------------------------------------------------------
        // "At the beginning of your end step, if you gained and lost life this
        //  turn, create a 1/1 black Bat creature token with flying."
        //  CR 603.1 + CR 603.4 + CR 111.4.
        // Intervening-if requires BOTH gained life (latch > 0) AND lost life
        // (Player.LifeLostThisTurn > 0) this turn.
        // ----------------------------------------------------------------
        var batEffect = Effect.WithContext(
            $"{CardName}: create a 1/1 black Bat token with flying " +
            "if you gained and lost life this turn",
            rc =>
            {
                CreateBatToken(rc.You(abilitySource), ResolvingGame.Zones(rc, null));
            });

        var batTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: Triggers.OnStepBegin(owner, StepStateType.End),
            effects: new IEffect[] { batEffect },
            activeZones: new[] { ZoneType.Battlefield },
            interveningIfFor: fired => GainedLife(fired) && (fired.SourceController() ?? owner).LifeLostThisTurn > 0);
        card.AddAbility(batTrigger);

        // ----------------------------------------------------------------
        // "{1}{B}, Pay 2 life: Draw a card." CR 602 activated ability.
        // Costs = ManaCostCost("{1}{B}") + PayLifeCost(2); no target. On
        // resolve the controller draws one card (CR 120) via Fx.DrawCards so a
        // DrawCardIntent routes through the ReplacementBus.
        // ----------------------------------------------------------------
        var drawEffect = new Effect(
            $"{CardName}: draw a card",
            ctx =>
            {
                Fx.DrawCards(ctx.You(abilitySource), 1);
                return ValueTask.CompletedTask;
            });

        card.AddAbility(new ActivatedAbility(
            source: card,
            controller: owner,
            costs: new ICost[] { new ManaCostCost(DrawManaCost), new PayLifeCost(DrawLifeCost) },
            effects: new IEffect[] { drawEffect }));

        return card;
    }

    /// <summary>
    /// CR 111.4 — create a single 1/1 black Bat creature token with Flying
    /// under <paramref name="controller"/>'s control. Routed through the
    /// count-1 token overload so token doublers can rewrite the count
    /// (CR 614 / CR 616.1c) when a <see cref="ZoneService"/> with a
    /// <see cref="ReplacementBus"/> is wired.
    /// </summary>
    private static void CreateBatToken(Player controller, ZoneService? zones)
    {
        var spec = new TokenFactory.TokenSpec(
            Name: "Bat",
            Power: 1,
            Toughness: 1,
            Subtypes: new[] { CardSubtype.Bat },
            Keywords: new[] { "Flying" },
            // CR 105 — printed "1/1 black Bat creature token".
            Colors: new[] { ManaColor.Black });

        TokenFactory.CreateOnBattlefield(
            spec, controller, count: 1, zones, zones?.Replacements);
    }
}
