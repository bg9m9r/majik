using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Krang, Master Mind (Teenage Mutant Ninja Turtles /
/// Universes Beyond, {6}{U}{U}).
///
/// Legendary Artifact Creature — Utrom Warrior 1/4. Oracle text:
///   "Affinity for artifacts (This spell costs {1} less to cast for each
///    artifact you control.)
///    When Krang enters, if you have fewer than four cards in hand, draw
///    cards equal to the difference.
///    Krang gets +1/+0 for each other artifact you control."
///
/// ## Implementation
///
/// ### Card identity
/// - Mana cost {6}{U}{U} (MV 8), printed P/T 1/4.
/// - Legendary Artifact Creature — Utrom Warrior. The base
///   <see cref="Creature"/> constructor registers only Creature; the
///   Artifact type is additively flagged via <c>AddCardType(Artifact)</c>
///   (mirrors <see cref="FrogmiteFactory"/> / <see cref="KappaCannoneerFactory"/>).
/// - Blue colour identity from the UU pips.
///
/// ### Affinity for artifacts (CR 702.40 / CR 117.7)
/// Wired via <see cref="CostReductionAbility.AffinityFor(CardType.Artifact)"/>
/// — identical to Frogmite, Myr Enforcer, and Sojourner's Companion. A
/// <see cref="KeywordAbility"/> marker "Affinity" is also attached for bot
/// discovery (mirrors the standard pattern). Because Krang is itself an
/// Artifact Creature, it counts as one of its own artifacts if already on
/// the battlefield — the printed wording is "each artifact you control"
/// (CR 702.40a), not "each other artifact".
///
/// ### ETB triggered ability with intervening-if (CR 603.1 / CR 603.4)
/// "When Krang enters, if you have fewer than four cards in hand, draw
/// cards equal to the difference."
/// Wired as a self-ETB <see cref="TriggeredAbility"/> with an
/// <see cref="TriggeredAbility.InterveningIf"/> gate that re-checks the
/// hand-size condition at both trigger-check time (CR 603.4 — triggers that
/// have an intervening-if check the condition when the event occurs AND when
/// the ability would resolve; neither Krang's ETB nor any other factory in
/// this engine models the resolve-time re-check separately — the single
/// <c>interveningIf</c> lambda is evaluated on both code paths by the
/// engine's trigger queue). The draw count is clamped to
/// <c>4 − handCount</c> (minimum 0) and routed through
/// <see cref="Fx.DrawCards"/> so empty-library detection
/// (<see cref="Player.MarkTriedToDrawFromEmptyLibrary"/>) runs correctly
/// per CR 704.5b.
///
/// ### Variable power — "+1/+0 for each other artifact you control"
/// CR 613.4c — a static ability that modifies power (layer 7c), declared as the
/// card's <see cref="PowerToughnessModifier"/> (#4476), so it works however the
/// card was built, an effect that sets base power and toughness keeps it, and a
/// copy has it. Artifacts are counted by their types after layer 4.
///
/// ## Wiring overloads
/// - <see cref="Create(Player)"/> — the card as a deck builds it.
/// - <see cref="Create(Player, TriggerManager?)"/> — also registers the ETB
///   trigger with a trigger manager (tests without a game).
/// </summary>
[CardName("Krang, Master Mind")]
public static class KrangMasterMindFactory
{
    public const string CardName = "Krang, Master Mind";
    public const string PrintedManaCost = "{6}{U}{U}";
    public const int PrintedPower = 1;
    public const int PrintedToughness = 4;

    /// <summary>
    /// The threshold used by Krang's ETB intervening-if (CR 603.4):
    /// "if you have fewer than four cards in hand".
    /// </summary>
    public const int HandThreshold = 4;

    private static readonly PowerToughnessModifier PerOtherArtifact = new(
        Power: ctx => ctx.PermanentsYouControl(CardType.Artifact).Count(c => !ReferenceEquals(c, ctx.Self)),
        Toughness: _ => 0);

    /// <summary>Construct Krang, Master Mind.</summary>
    public static Creature Create(Player owner) => Create(owner, triggers: null);

    /// <summary>
    /// Construct Krang, Master Mind.
    /// </summary>
    /// <param name="owner">Card owner / initial controller.</param>
    /// <param name="triggers">
    ///   <see cref="TriggerManager"/> for the ETB hand-refill trigger. May
    ///   be null — the trigger is attached to the card either way.
    /// </param>
    public static Creature Create(Player owner, TriggerManager? triggers)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: CardName,
            manaCost: PrintedManaCost,
            power: PrintedPower,
            toughness: PrintedToughness,
            supertypes: new[] { CardSupertype.Legendary },
            subtypes: new[] { CardSubtype.Utrom, CardSubtype.Warrior });
        Permanent abilitySource = card;

        // CR 301.1 / 302.1 — Krang is a Legendary Artifact Creature.
        // The base Creature constructor registers only CardType.Creature;
        // additively flag the Artifact type so HasType(Artifact) passes.
        // This also allows Krang to count itself for Affinity if already
        // on the battlefield (printed wording: "each artifact you control",
        // not "each OTHER artifact" — CR 702.40a).
        card.AddCardType(CardType.Artifact);

        card.SetOwner(owner);
        card.SetController(owner);

        // ----------------------------------------------------------------
        // Affinity for artifacts (CR 702.40 / CR 117.7).
        // Wired via CostReductionAbility.AffinityFor(Artifact) — identical
        // shape to Frogmite, Myr Enforcer, Sojourner's Companion. The
        // KeywordAbility marker "Affinity" is attached alongside for bot
        // discovery and keyword-scan callers.
        // ----------------------------------------------------------------
        card.AddAbility(CostReductionAbility.AffinityFor(CardType.Artifact));
        card.AddAbility(new KeywordAbility("Affinity", card, owner));

        // ----------------------------------------------------------------
        // ETB triggered ability with intervening-if (CR 603.1 / CR 603.4).
        //   "When Krang enters, if you have fewer than four cards in hand,
        //    draw cards equal to the difference."
        //
        // The interveningIf lambda reads the controller's current hand
        // count and returns true when handCount < 4. The lambda captures
        // the card reference so it can resolve the live controller at call
        // time (owner may not be the controller after a control-change
        // effect, though in practice Krang is a legendary creature and
        // control-changing is rare). The draw count is:
        //   HandThreshold − handCount   (always ≥ 1 when the gate passes)
        // Routed through Fx.DrawCards so empty-library detection works
        // (CR 704.5b / CR 120.3).
        // ----------------------------------------------------------------
        var etbCondition = Triggers.OnEnterBattlefieldSelf(card);

        var etbEffect = Effect.WithContext(
            $"{CardName}: draw cards up to 4-card hand threshold",
            rc =>
            {
                var controller = rc.You(abilitySource);
                var handCount = controller.Zones.Hand.GetCards().Count();

                // Re-check the intervening-if condition at resolution time
                // (CR 603.4 — the condition must be true both when the
                // trigger event occurs AND when the ability would resolve).
                if (handCount >= HandThreshold) return;

                var drawCount = HandThreshold - handCount;
                Fx.DrawCards(controller, drawCount);
            });

        var etbTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: etbCondition,
            effects: new IEffect[] { etbEffect },
            interveningIf: () =>
            {
                var controller = abilitySource.Controller ?? owner;
                return controller.Zones.Hand.GetCards().Count() < HandThreshold;
            },
            activeZones: new[] { ZoneType.Battlefield });

        card.AddAbility(etbTrigger);
        triggers?.RegisterTriggeredAbility(etbTrigger);

        // "Krang gets +1/+0 for each other artifact you control." (CR 613.4c)
        card.DefinePowerToughnessModifier(PerOtherArtifact);

        return card;
    }
}
