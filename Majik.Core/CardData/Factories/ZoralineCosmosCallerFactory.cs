using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.Services;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Zoraline, Cosmos Caller (Edge of Eternities,
/// <c>{1}{W}{B}</c>). Legendary Creature — Bat Cleric. 3/3.
///
/// Oracle text (Scryfall-verified):
/// <list type="number">
///   <item>"Flying, vigilance"</item>
///   <item>"Whenever a Bat you control attacks, you gain 1 life."</item>
///   <item>"Whenever Zoraline enters or attacks, you may pay <c>{W}{B}</c>
///       and 2 life. When you do, return target nonland permanent card
///       with mana value 3 or less from your graveyard to the battlefield
///       with a finality counter on it."</item>
/// </list>
///
/// ## Shape source
/// Card identity (name, <c>{1}{W}{B}</c>, 3/3, Legendary Creature — Bat
/// Cleric, Flying + Vigilance) is loaded from
/// <c>Majik.Core/CardData/Cards/zoraline-cosmos-caller.json</c> via
/// <see cref="CardDefinitionLoader.FromEmbeddedResource"/> and built through
/// <see cref="CardDefinitionFactory"/> (the <c>keywords</c> array carries
/// Flying CR 702.9 + Vigilance CR 702.21). The two triggered abilities are
/// attached in code below.
///
/// ## Implemented (v1)
/// <list type="bullet">
///   <item><b>Ability 2 — Bat-attack lifegain (CR 508.1f / 603.6a)</b>:
///   wired over <see cref="CreatureAttacksEvent"/> matching any attacker
///   that (a) the owner controls and (b) has the <see cref="CardSubtype.Bat"/>
///   subtype. Zoraline herself is a Bat, so her own attack also fires this
///   (CR 508.1f — one event per declared attacker). Effect:
///   <see cref="Player.GainLife"/>(1).</item>
///
///   <item><b>Ability 3 — enter/attack reflexive reanimation</b>: a single
///   <see cref="TriggeredAbility"/> whose condition matches Zoraline's own
///   ETB (<see cref="Triggers.OnEnterBattlefieldSelf"/>) OR her own attack
///   (<see cref="Triggers.OnAttackSelf"/>). On resolution the controller's
///   agent is asked whether to pay the optional <c>{W}{B}</c> + 2 life
///   (an action taken as the ability resolves, not a cost of it; it is paid
///   only if both halves can be paid, CR 118.3 / 119.4). The trigger itself
///   targets nothing. When paid, "When you do, …" is a separate reflexive
///   trigger (CR 603.12, <see cref="ReflexiveTrigger"/>) with Zoraline as
///   its source: it goes on the stack the next time a player would receive
///   priority, its target nonland permanent card with mana value 3 or less
///   in the controller's graveyard is chosen then (removed with no legal
///   target, CR 603.3d), and it returns that card to the battlefield under
///   their control with a <see cref="CounterType.Finality"/> counter on it
///   (CR 122.1m). Only on the no-game direct-resolution path does it pick
///   the first eligible card in the graveyard.</item>
/// </list>
///
/// <para>
/// <b>Finality counter wiring</b>: the factory eagerly calls
/// <see cref="FinalityCounterReplacement.Register"/> on the supplied
/// <see cref="ReplacementBus"/> so the die-redirect is in place for any
/// finality-marked permanent Zoraline returns (CR 122.1m — a permanent with
/// a finality counter that would die is exiled instead). Idempotent.
/// </para>
///
/// </summary>
[CardName("Zoraline, Cosmos Caller")]
public static class ZoralineCosmosCallerFactory
{
    public const string CardName = "Zoraline, Cosmos Caller";

    /// <summary>The combined-cost mana half — <c>{W}{B}</c> (CR 601.2b).</summary>
    public const string ReflexiveManaCost = "{W}{B}";

    /// <summary>The combined-cost life half — 2 life (CR 118.4).</summary>
    public const int ReflexiveLifeCost = 2;

    /// <summary>"Mana value 3 or less" reanimation cap (CR 202.3b).</summary>
    public const int MaxReanimateManaValue = 3;

    private static readonly CardDefinition Definition =
        CardDefinitionLoader.FromEmbeddedResource("zoraline-cosmos-caller");

    /// <summary>
    /// Construct Zoraline for the dispatcher / shape-test path: no
    /// <see cref="TriggerManager"/>, <see cref="ZoneService"/>,
    /// <see cref="ReplacementBus"/>, or <see cref="IEventBus"/> wired.
    /// Identity + ability shape are fully populated; live bus-driven trigger
    /// firing is a no-op.
    /// </summary>
    public static Creature Create(Player owner) =>
        Create(owner, triggers: null, zoneService: null,
            replacements: null, eventBus: null);

    /// <summary>The real game's build (#4006): finality counters (CR 122.1m) are a rule of the game once a card can put them, registered on the game's bus when the card is built and kept after it leaves; the counters it puts go through the bus of the game they are put in (CountersService).</summary>
    public static Creature Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return ctx.ReplacementsForTheGame(bus =>
        {
            FinalityCounterReplacement.Register(bus);
            return Create(ctx.Owner, triggers: null, zoneService: null, replacements: null, eventBus: null);
        });
    }

    /// <summary>
    /// Construct Zoraline with optional engine plumbing. Each dependency is
    /// independent:
    /// <list type="bullet">
    ///   <item><paramref name="triggers"/> registers both triggered
    ///   abilities so the trigger bus surfaces them.</item>
    ///   <item><paramref name="zoneService"/> routes graveyard → battlefield
    ///   for ability 3's reanimation so ETB triggers on the returning
    ///   permanent fire (CR 603.6a).</item>
    ///   <item><paramref name="replacements"/> is where
    ///   <see cref="FinalityCounterReplacement"/> registers and where the
    ///   finality counter placement routes.</item>
    ///   <item><paramref name="eventBus"/> publishes the
    ///   <see cref="CounterAddedEvent"/> for downstream counters-matter
    ///   triggers.</item>
    /// </list>
    /// </summary>
    internal static Creature Create(
        Player owner,
        TriggerManager? triggers,
        ZoneService? zoneService,
        ReplacementBus? replacements,
        IEventBus? eventBus)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = (Creature)CardDefinitionFactory.Build(Definition, owner);
        card.SetOwner(owner);
        card.SetController(owner);

        // Finality counter infrastructure — register the global die-redirect
        // (idempotent). Without this, the counter ability 3 stamps does
        // nothing on the returned permanent's eventual death (CR 122.1m).
        if (replacements != null)
        {
            FinalityCounterReplacement.Register(replacements);
        }

        // ----------------------------------------------------------------
        // Ability 2 — "Whenever a Bat you control attacks, you gain 1 life."
        // CR 508.1f / 603.6a. One CreatureAttacksEvent per declared
        // attacker; filter to Bat-subtyped attackers the owner controls.
        // Zoraline herself is a Bat, so her own attack fires this too.
        // ----------------------------------------------------------------
        var batLifegainEffect = new Effect(
            $"{CardName}: you gain 1 life (a Bat you control attacked)",
            () => Fx.GainLife(owner, 1));

        var batAttackTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: new EventTriggerCondition<CreatureAttacksEvent>((e, _) =>
                e.Attacker.HasSubtype(CardSubtype.Bat)
                && ReferenceEquals(e.Attacker.Controller, owner)),
            effects: new IEffect[] { batLifegainEffect },
            activeZones: new[] { ZoneType.Battlefield });

        card.AddAbility(batAttackTrigger);
        triggers?.RegisterTriggeredAbility(batAttackTrigger);

        // ----------------------------------------------------------------
        // Ability 3 — "Whenever Zoraline enters or attacks, you may pay
        // {W}{B} and 2 life. When you do, return target nonland permanent
        // card with mana value 3 or less from your graveyard to the
        // battlefield with a finality counter on it."
        //
        // "Enters or attacks" is two distinct trigger events (CR 603.6a ETB
        // + CR 508.1f attack) that share one effect. ITriggerCondition
        // subscribes per concrete event type, so this is modelled as TWO
        // TriggeredAbility instances sharing the same reflexive-reanimation
        // resolution (BuildReanimateAbility), matching how the engine
        // dispatches each event type separately.
        // ----------------------------------------------------------------
        var etbReanimate = BuildReanimateAbility(
            card, owner, Triggers.OnEnterBattlefieldSelf(card),
            zoneService, replacements, eventBus);
        card.AddAbility(etbReanimate);
        triggers?.RegisterTriggeredAbility(etbReanimate);

        var attackReanimate = BuildReanimateAbility(
            card, owner, Triggers.OnAttackSelf(card),
            zoneService, replacements, eventBus);
        card.AddAbility(attackReanimate);
        triggers?.RegisterTriggeredAbility(attackReanimate);

        return card;
    }

    /// <summary>
    /// Build one of ability 3's two triggered abilities (ETB or attack) over
    /// <paramref name="condition"/>. Both carry the same "you may pay; when
    /// you do" effect and target nothing themselves — the reanimation target
    /// belongs to the reflexive trigger (CR 603.12).
    /// </summary>
    private static TriggeredAbility BuildReanimateAbility(
        Creature zoraline, Player owner, ITriggerCondition condition,
        ZoneService? zoneService, ReplacementBus? replacements, IEventBus? eventBus)
    {
        var effect = new Effect(
            $"{CardName}: may pay {ReflexiveManaCost} and {ReflexiveLifeCost} life; " +
            "when you do, return target nonland permanent card with mana value 3 or " +
            "less from your graveyard with a finality counter",
            async ctx => await ResolveReanimate(
                    zoraline, owner, ResolvingGame.Zones(ctx, zoneService), ResolvingGame.Replacements(ctx, replacements), ResolvingGame.EventBus(ctx, eventBus), ctx)
                .ConfigureAwait(false));

        return new TriggeredAbility(
            source: zoraline,
            controller: owner,
            condition: condition,
            effects: new IEffect[] { effect },
            activeZones: new[] { ZoneType.Battlefield });
    }

    /// <summary>
    /// Resolve ability 3. Ask the controller's agent whether to pay the
    /// optional {W}{B} + 2 life. On yes + payable, pay the mana and lose 2
    /// life; then the reflexive "When you do, …" trigger fires (CR 603.12):
    /// its target nonland permanent card with mana value ≤ 3 in the
    /// controller's graveyard is chosen when it is put on the stack, and it
    /// returns that card to the battlefield under their control with a
    /// finality counter.
    /// </summary>
    private static async System.Threading.Tasks.ValueTask ResolveReanimate(
        Creature zoraline, Player owner,
        ZoneService? zoneService, ReplacementBus? replacements,
        IEventBus? eventBus, ResolutionContext ctx)
    {
        var controller = zoraline.Controller ?? owner;
        var manaCost = ManaCost.Parse(ReflexiveManaCost);

        // A null agent (raw shape path) means no decision surface — treat as
        // "did not pay" so nothing triggers (clean no-op).
        if (Majik.Core.Primitives.ResolutionPayment.AgentFor(controller, ctx) == null) return;

        // CR 601.2b — both halves, through the one resolution payment (#3952):
        // asked only when the mana (pool and untapped sources, CR 605.3a) and
        // the life (CR 119.4) can both be paid; the payment is the question,
        // so the reflexive trigger asks nothing more.
        var offer = PaymentOffer.MayPay(controller, manaCost, zoraline,
            "return a nonland permanent card with mana value 3 or less from your graveyard",
            BotIntent.Reanimate, new Majik.Core.Costs.ICost[] { new Majik.Core.Costs.PayLifeCost(ReflexiveLifeCost) });
        await ReflexiveTrigger.WhenYouDoAsync(ctx, controller, may: false,
            question: offer.Question,
            intent: BotIntent.Reanimate | BotIntent.CardAdvantage,
            action: async () => await Majik.Core.Primitives.ResolutionPayment.TryPayAsync(offer, ctx).ConfigureAwait(false),
            // CR 603.12 — "When you do, return target nonland permanent card
            // with mana value 3 or less from your graveyard to the battlefield
            // with a finality counter on it."
            trigger: () => ReflexiveTrigger.Create(zoraline, controller,
                "Return target nonland permanent card with mana value 3 or less from your graveyard to the battlefield with a finality counter on it",
                new IEffect[]
                {
                    Effect.WithContext($"{CardName}: return target card with a finality counter", returnRc =>
                    {
                        // The chosen target; the first eligible card only on
                        // the no-game direct-resolution path (no targets chosen).
                        var pick = (returnRc.ChosenTargets.Count > 0 && returnRc.ChosenTargets[0].Count > 0
                                ? returnRc.ChosenTargets[0][0] as ICard
                                : null)
                            ?? (returnRc.Game is null
                                ? controller.Zones.Graveyard.GetCards().FirstOrDefault(IsEligible)
                                : null);
                        if (pick == null || !IsEligible(pick)) return;

                        // CR 608.2b — the target card must still be in the
                        // controller's graveyard at resolution.
                        if (pick.Zone != ZoneType.Graveyard) return;
                        if (!controller.Zones.Graveyard.GetCards().Contains(pick)) return;

                        // Graveyard → battlefield under the controller. Route
                        // through ZoneService when wired so ETB triggers fire
                        // (CR 603.6a).
                        Fx.ReturnFromGraveyardToBattlefield(pick, controller, ResolvingGame.Zones(returnRc, zoneService));

                        // "With a finality counter on it" — CR 122.1m. Route
                        // through CountersService.Add so the placement publishes
                        // its post-commit event and honours the replacement bus.
                        if (pick is Permanent finalityTarget)
                        {
                            CountersService.Add(
                                finalityTarget, CounterType.Finality, 1, ResolvingGame.Replacements(returnRc, replacements), ResolvingGame.EventBus(returnRc, eventBus));
                        }
                    }),
                },
                new[] { GraveyardTargetRequest(controller) })).ConfigureAwait(false);
    }

    /// <summary>CR 115.1 — "target nonland permanent card with mana value 3 or
    /// less from your graveyard".</summary>
    private static TargetRequest GraveyardTargetRequest(Player controller) => new(
        Description: "target nonland permanent card with mana value 3 or less in your graveyard",
        MinTargets: 1,
        MaxTargets: 1,
        LegalCandidates: Array.Empty<object>(),
        Intent: BotIntent.Reanimate | BotIntent.CardAdvantage,
        CandidateGatherer: _ => controller.Zones.Graveyard.GetCards()
            .Where(IsEligible)
            .Cast<object>()
            .ToList());

    /// <summary>
    /// "Nonland permanent card with mana value 3 or less" — CR 110.4a /
    /// CR 202.3b. A permanent card is one with a permanent card type
    /// (creature / artifact / enchantment / planeswalker / battle); "nonland"
    /// excludes lands; the mana value cap is 3.
    /// </summary>
    private static bool IsEligible(ICard card) =>
        !card.HasType(CardType.Land)
        && IsPermanentCard(card)
        && card is Card concrete
        && concrete.ManaCostValue.TotalValue <= MaxReanimateManaValue;

    /// <summary>
    /// A "permanent card" is a card with one of the permanent card types
    /// (CR 110.4a). Land is included here for completeness but the
    /// <see cref="IsEligible"/> caller has already excluded lands ("nonland").
    /// </summary>
    private static bool IsPermanentCard(ICard card) =>
        card.HasType(CardType.Creature)
        || card.HasType(CardType.Artifact)
        || card.HasType(CardType.Enchantment)
        || card.HasType(CardType.Planeswalker)
        || card.HasType(CardType.Land);
}
