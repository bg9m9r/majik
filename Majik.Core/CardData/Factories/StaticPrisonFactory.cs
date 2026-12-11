using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Decisions;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Static Prison (Modern Horizons 3), Enchantment {W}:
///   "When this enchantment enters, exile target nonland permanent an opponent
///    controls until this enchantment leaves the battlefield. You get {E}{E}.
///    At the beginning of your first main phase, sacrifice this enchantment
///    unless you pay {E}."
///
/// The enters ability is declarative (<c>static-prison.json</c>): the shared
/// <c>exile_until_leaves</c> verb (the Banishing Light family, with its linked
/// return when this leaves, CR 610.3) and <c>gain_energy_self</c> (CR 107.14).
/// The main-phase upkeep cost is added here: "your first main phase" is the
/// precombat main phase (CR 505.1). Paying {E} is asked with a yes/no prompt
/// until the shared resolution payment carries energy (#3992).
/// </summary>
[CardName("Static Prison")]
public static class StaticPrisonFactory
{
    public const string CardName = "Static Prison";
    public const string PrintedManaCost = "{W}";
    public const string Slug = "static-prison";

    /// <summary>Energy paid each first main phase to keep it.</summary>
    public const int KeepCost = 1;

    private static readonly CardDefinition Definition =
        CardDefinitionLoader.FromEmbeddedResource(Slug);

    public static Enchantment Create(Player owner) =>
        Create(owner, eventBus: null, triggers: null);

    public static Enchantment Create(
        Player owner,
        IEventBus? eventBus,
        TriggerManager? triggers)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var built = CardDefinitionFactory.Build(Definition, owner);
        if (built is not Enchantment card)
        {
            throw new InvalidOperationException(
                $"Expected '{CardName}' to materialise as an Enchantment but got '{built.GetType().Name}'.");
        }
        Permanent abilitySource = card;
        card.SetOwner(owner);
        card.SetController(owner);

        // CR 505.1, 117.12 — "sacrifice this enchantment unless you pay {E}".
        var keepEffect = new Effect(
            $"{CardName}: sacrifice it unless you pay {{E}}",
            async ctx =>
            {
                // CR 603.3a (#4225) — "you" is the resolving ability's controller.
                var controller = ctx.You(abilitySource);
                // CR 701.17a — only a permanent on the battlefield can be
                // sacrificed; once it has left there is nothing to keep.
                if (ctx.SourceIsStillThatPermanent(abilitySource) && !await PaysToKeep(ctx, controller).ConfigureAwait(false)
                    && ctx.SourceIsStillThatPermanent(abilitySource))
                    await SacrificeAsync(abilitySource, controller, ResolvingGame.EventBus(ctx, eventBus), ctx).ConfigureAwait(false);
            });

        var keepTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: Triggers.OnStepBegin(owner, Majik.Core.StateMachine.StepStateType.PreCombatMain),
            effects: new IEffect[] { keepEffect },
            activeZones: new[] { ZoneType.Battlefield });
        card.AddAbility(keepTrigger);

        if (triggers != null)
        {
            foreach (var ability in card.Abilities.OfType<ITriggeredAbility>())
            {
                triggers.RegisterTriggeredAbility(ability);
            }
        }

        return card;
    }

    /// <summary>CR 701.17a — sacrificed through the resolving game's bus (the
    /// one its players are seated in), so the move is announced there.</summary>
    private static async ValueTask SacrificeAsync(Permanent card, Player controller, IEventBus? bus, ResolutionContext rc)
    {
        // CR 701.21a — only if the controller still controls it (#4225).
        await Fx.SacrificeIfYouControlAsync(card, controller, rc).ConfigureAwait(false);
    }

    private static async ValueTask<bool> PaysToKeep(ResolutionContext ctx, Player controller)
    {
        if (controller.EnergyCounters < KeepCost) return false;
        // No decision-maker: keep it when affordable. The intent says what
        // paying keeps: the removal (the exiled card stays exiled). {E} is not
        // yet a cost the shared payment carries (#3992).
        var pay = !ctx.Decisions.IsSeated(controller) || await ctx.Decisions.MayAsync(
            controller, ctx.Game, $"Pay {{E}} to keep {CardName}? If you don't, sacrifice it.",
            BotIntent.Removal, CardName, ctx.Ct).ConfigureAwait(false);
        return pay && controller.PayEnergy(KeepCost);
    }
}
