using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Primitives;
using Majik.Core.Services;
using Majik.Core.Targeting;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Enduring Tenacity (Duskmourn: House of Horror,
/// {2}{B}{B}). Enchantment Creature — Snake Glimmer 4/3. Oracle text
/// (verified against Scryfall):
///   "Whenever you gain life, target opponent loses that much life.
///    When Enduring Tenacity dies, if it was a creature, return it to the
///    battlefield under its owner's control. It's an enchantment. (It's not a
///    creature.)"
///
/// The base shape (name, Creature + Enchantment types, Snake + Glimmer
/// subtypes, {2}{B}{B}, 4/3) is materialised from the embedded JSON definition
/// (<c>enduring-tenacity.json</c>) via
/// <see cref="CardDefinitionLoader.FromEmbeddedResource"/> +
/// <see cref="CardDefinitionFactory.Build"/>. The JSON declares no abilities —
/// the lifegain-drain trigger and the dies → return-as-enchantment trigger are
/// layered on here (same JSON-backed-identity + code-attached-behaviour posture
/// as <see cref="EnduringCuriosityFactory"/>, its sibling in the "Enduring"
/// cycle).
///
/// ## Implemented (v1)
///
/// - <b>"Whenever you gain life, target opponent loses that much life."
///   (CR 119.3 / CR 603.6a / CR 603.7)</b>: a <see cref="TriggeredAbility"/>
///   over <see cref="LifeChangedEvent"/> filtered (via
///   <see cref="Triggers.OnLifeGainedByPlayer"/>) to the controller AND
///   strictly-positive deltas (NewLife &gt; PreviousLife — life *gain*, not
///   life loss). The "that much" amount is the firing's own
///   <see cref="TriggeredAbility.TriggeringAmount"/>. The "target opponent"
///   clause is a 1..1 target request (CR 603.3d / 115.1) like Sanguine Bond;
///   the drain hits only the chosen opponent.
///
/// - <b>Dies → return as an enchantment (CR 603.4, 603.10a, 205.1a, 613.1d)</b>:
///   a <see cref="TriggeredAbility"/> over <see cref="Triggers.OnDiesAsACreature"/>,
///   which reads the type the card had as it left, with
///   <c>activeZones = {Battlefield, Graveyard}</c>. On resolution the card
///   returns under its owner's control and <see cref="TypeEffects.NotACreature"/>
///   is registered on the object it returned as: it ends when that object leaves
///   (CR 400.7), and a death as an enchantment returns nothing.
/// </summary>
[CardName("Enduring Tenacity")]
public static class EnduringTenacityFactory
{
    // Duskmourn "Enduring" cycle sibling of EnduringCuriosityFactory.
    public const string CardName = "Enduring Tenacity";
    public const string Slug = "enduring-tenacity";

    /// <summary>
    /// Construct Enduring Tenacity with no live runtime services. Both triggers
    /// are attached for shape inspection. This is the overload
    /// <see cref="NamedCardFactory"/> dispatches to.
    /// </summary>
    public static Creature Create(Player owner) =>
        Create(owner, triggers: null, continuousEffects: null, zoneService: null);

    /// <summary>
    /// Construct Enduring Tenacity with optional runtime services.
    /// </summary>
    /// <param name="owner">Card owner / initial controller.</param>
    /// <param name="triggers">When supplied, both triggered abilities are
    /// registered so the matching events land them on the stack
    /// automatically.</param>
    /// <param name="continuousEffects">The layers service the returned card's
    /// "It's an enchantment" effect is registered on when no resolving game gives
    /// one.</param>
    /// <param name="zoneService">When supplied, the dies trigger's graveyard →
    /// battlefield return routes through <see cref="ZoneService.MoveCard"/> so
    /// ETB triggers fire (CR 603.6a); raw-zone fallback otherwise.</param>
    public static Creature Create(
        Player owner,
        TriggerManager? triggers,
        ContinuousEffectsService? continuousEffects,
        ZoneService? zoneService)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Base shape from the embedded JSON definition (name, Creature +
        // Enchantment types, Snake + Glimmer subtypes, {2}{B}{B}, 4/3). The JSON
        // carries no abilities — both triggers are layered on below.
        var definition = CardDefinitionLoader.FromEmbeddedResource(Slug);
        var card = (Creature)CardDefinitionFactory.Build(definition, owner);
        Permanent abilitySource = card;

        // ----------------------------------------------------------------
        // "Whenever you gain life, target opponent loses that much life."
        //   CR 119.3 / 603.6a / 603.7.
        // Triggers.OnLifeGainedByPlayer filters LifeChangedEvent to the
        // controller AND NewLife > PreviousLife (strictly-positive delta).
        // The opponent is a chosen target (CR 603.3d / 115.1); the drain is this
        // firing's own amount (mirrors Sanguine Bond).
        // ----------------------------------------------------------------
        TriggeredAbility? lifegainTrigger = null;

        var drainEffect = Effect.WithContext(
            $"{CardName}: target opponent loses that much life",
            ctx =>
            {
                if (lifegainTrigger == null) return;
                var amount = lifegainTrigger.TriggeringAmount ?? 0;
                if (amount <= 0) return;

                var chosen = lifegainTrigger.ChosenTargets;
                if (chosen.Count == 0 || chosen[0].Count == 0) return;

                if (chosen[0][0] is not Player target) return;
                if (ReferenceEquals(target, ctx.You(abilitySource))) return; // opponent only
                if (target.HasLost) return; // CR 608.2b

                Fx.LoseLife(target, amount);
            });

        lifegainTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: Triggers.OnLifeGainedByPlayer(owner),
            effects: new IEffect[] { drainEffect },
            activeZones: new[] { ZoneType.Battlefield },
            targetRequests: new[]
            {
                TargetRequest.For(TargetSpec.Opponent(), BotIntent.Burn),
            });
        card.AddAbility(lifegainTrigger);
        triggers?.RegisterTriggeredAbility(lifegainTrigger);

        // ----------------------------------------------------------------
        // "When Enduring Tenacity dies, if it was a creature, return it to the
        //  battlefield under its owner's control. It's an enchantment. (It's
        //  not a creature.)" (CR 603.6c / CR 701.20 / CR 205.2 / 613.1d).
        // ----------------------------------------------------------------
        var diesTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: Triggers.OnDiesAsACreature(card),
            effects: new IEffect[]
            {
                Majik.Core.Abilities.Effect.WithContext(
                    $"{CardName}: dies — if it was a creature, return it as a (non-creature) enchantment",
                    rc =>
                    {
                        if (rc.SourceIsStillThatCard(abilitySource, ZoneType.Graveyard))
                            ReturnAsEnchantment(abilitySource, ResolvingGame.Zones(rc, zoneService), ResolvingGame.Effects(rc, continuousEffects));
                    }),
            },
            activeZones: new[] { ZoneType.Battlefield, ZoneType.Graveyard });
        card.AddAbility(diesTrigger);
        triggers?.RegisterTriggeredAbility(diesTrigger);

        if (continuousEffects != null)
        {
            card.ActiveEffects = continuousEffects;
        }

        return card;
    }

    /// <summary>
    /// Resolve the dies trigger: if the card was a creature when it died, return
    /// it from the graveyard to the battlefield under its owner's control as an enchantment.
    /// Exposed for direct invocation by tests.
    /// </summary>
    public static void ReturnAsEnchantment(
        Permanent card,
        ZoneService? zoneService,
        ContinuousEffectsService? effects)
    {
        ArgumentNullException.ThrowIfNull(card);

        // CR 608.2 — the card must still be in the graveyard at resolution.
        if (card.Zone != ZoneType.Graveyard) return;

        var owner = card.Owner;
        if (owner == null) return;

        // CR 701.20 — graveyard → battlefield under its owner's control.
        Fx.ReturnFromGraveyardToBattlefield(card, owner, zoneService);
        if (card.Zone != ZoneType.Battlefield) return;

        // CR 205.1a, 613.1d, 611.2a — "It's an enchantment. (It's not a
        // creature.)": an effect on the object it returned as, until it leaves.
        effects?.Register(TypeEffects.NotACreature(card));
    }

    /// <summary>
    /// Test hook — stamp the pending "that much" amount on
    /// <paramref name="tenacity"/> directly. Shape-only tests use this to assert
    /// the drain body without a life change.
    /// </summary>
    public static void SetPendingGainAmount(Creature tenacity, int amount)
    {
        ArgumentNullException.ThrowIfNull(tenacity);
        tenacity.Abilities.OfType<TriggeredAbility>()
            .Single(a => a.Condition.EventType == typeof(LifeChangedEvent))
            .SetTriggeringAmount(amount);
    }
}
