using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Decisions;
using Majik.Core.Events;
using Majik.Core.Keywords;
using Majik.Core.Players;
using Majik.Core.Players.Agents;
using Majik.Core.Targeting;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Architects of Will (Alara Reborn, {2}{U}{B}).
///
/// Artifact Creature — Human Wizard 3/3. Oracle text (Scryfall):
///   "When this creature enters, look at the top three cards of target
///    player's library, then put them back in any order.
///    Cycling {U/B} ({U/B}, Discard this card: Draw a card.)"
///
/// ## Implemented (v1)
///
/// - <b>Artifact Creature — Human Wizard {2}{U}{B} 3/3</b>. Base
///   <see cref="Creature"/> constructor registers
///   <see cref="CardType.Creature"/>; <see cref="CardType.Artifact"/> is
///   additively flagged via <see cref="Card.AddCardType"/> for the
///   printed "Artifact Creature" type-line (CR 205.2a — mirrors
///   <see cref="ShardlessAgentFactory"/> / <see cref="ArcboundRavagerFactory"/>).
///
/// - <b>ETB trigger</b> (CR 603.6a): "When this creature enters, look at
///   the top three cards of target player's library, then put them back
///   in any order." Wired via <see cref="Triggers.OnEnterBattlefieldSelf"/>
///   with one 1..1 "target player" <see cref="Targeting.TargetRequest"/>.
///   On resolve the controller's <see cref="IPlayerAgent"/> puts the
///   peeked top three back in any order through the shared reorder question
///   <see cref="Majik.Core.Decisions.EffectQuestions.ReorderTopAsync"/> (CR 401.4; not a scry, nothing goes to the
///   bottom). With no agent registered, the peeked cards
///   are returned in their original order (pre-agent legacy fallback —
///   same shape as <see cref="PonderFactory"/>'s default-keep posture).
///
/// - <b>Cycling {U/B}</b> (CR 702.32) — routed through the shared
///   <see cref="CyclingFactory.Build"/> primitive with cycle cost
///   <see cref="ManaCostCost"/>("{U/B}"). The primitive attaches the
///   <see cref="ActivatedAbility"/> + a <see cref="KeywordAbility"/>
///   "Cycling" marker, layers the <see cref="DiscardSelfCost"/>
///   hand-zone gate (CR 702.32a) onto the cost stack, and on resolve
///   publishes <see cref="CardCycledEvent"/> for any "Whenever a player
///   cycles" triggers (CR 702.32d — Lightning Rift, Living End cascade
///   shells, Curator of Mysteries scry-1).
///
/// ## Wiring overloads
///
/// - <see cref="Create(Player)"/> — card shape only. ETB trigger
///   attached for shape inspection; cycling activated ability attached
///   with no event bus (no CardCycledEvent publication).
/// - <see cref="Create(Player, TriggerManager?, IEventBus?)"/> — fully
///   wired. ETB trigger registered for bus-driven firing; cycling
///   resolve publishes <see cref="CardCycledEvent"/> against the bus.
///
/// CR rule references: 205.2a (Artifact + Creature multi-type),
/// 205.3m (Human / Wizard subtypes), 603.6a (ETB), 701.20 (Scry
/// reorder pipeline reused for the look-and-put-back), 702.32 (Cycling).
/// </summary>
[CardName("Architects of Will")]
public static class ArchitectsOfWillFactory
{
    public const string CardName = "Architects of Will";
    public const string PrintedManaCost = "{2}{U}{B}";
    public const int Power = 3;
    public const int Toughness = 3;
    public const int LookAtCount = 3;
    public const string CyclingCost = "{U/B}";

    /// <summary>
    /// Construct Architects of Will with no live ZoneService / TriggerManager
    /// wiring. ETB trigger is attached for shape inspection; cycling
    /// ability attached without an event bus (shape-only — no
    /// <see cref="CardCycledEvent"/> publication).
    /// </summary>
    public static Creature Create(Player owner) =>
        Create(owner, triggers: null, eventBus: null);

    /// <summary>
    /// Construct Architects of Will. When <paramref name="triggers"/> is
    /// supplied the ETB trigger is registered so a self-enter
    /// <see cref="CardMovedEvent"/> queues the look-and-reorder body.
    /// When <paramref name="eventBus"/> is supplied the cycling resolve
    /// body publishes <see cref="CardCycledEvent"/> so CR 702.32d
    /// "Whenever a player cycles" triggers fire.
    /// </summary>
    public static Creature Create(
        Player owner,
        TriggerManager? triggers,
        IEventBus? eventBus)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: CardName,
            manaCost: PrintedManaCost,
            power: Power,
            toughness: Toughness,
            subtypes: new[] { CardSubtype.Human, CardSubtype.Wizard });
        Permanent abilitySource = card;

        card.SetOwner(owner);
        card.SetController(owner);

        // CR 205.2a — Artifact Creature multi-type. Base Creature ctor
        // only registers CardType.Creature; flag Artifact additively.
        card.AddCardType(CardType.Artifact);

        // ----------------------------------------------------------------
        // ETB trigger — CR 603.6a.
        //   "When this creature enters, look at the top three cards of
        //    target player's library, then put them back in any order."
        // Single 1..1 "target player" TargetRequest; on resolve the
        // controller orders the peeked top three through the
        // shared reorder question (CR 401.4; not a scry).
        // ----------------------------------------------------------------
        TriggeredAbility? etbTrigger = null;

        var etbEffect = new Effect(
            $"{CardName}: look at top {LookAtCount}, put back in any order",
            async ctx =>
            {
                if (etbTrigger is null) return;
                if (etbTrigger.ChosenTargets.Count == 0
                    || etbTrigger.ChosenTargets[0].Count == 0)
                {
                    // CR 608.2b — no legal target, do nothing.
                    return;
                }

                if (etbTrigger.ChosenTargets[0][0] is not Player target)
                {
                    return;
                }

                var controller = ctx.You(abilitySource);
                // CR 401.4 — the controller puts the target player's top cards
                // back in any order; not a scry (CR 701.22).
                await ctx.Decisions.ReorderTopAsync(
                    controller, target, ctx.Game, LookAtCount, "Put the cards back on top of the library in any order")
                    .ConfigureAwait(false);
            });

        etbTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: Triggers.OnEnterBattlefieldSelf(card),
            effects: new IEffect[] { etbEffect },
            activeZones: new[] { ZoneType.Battlefield },
            targetRequests: new[]
            {
                TargetRequest.For(TargetSpec.Player(), BotIntent.LibraryReorder),
            });

        card.AddAbility(etbTrigger);
        triggers?.RegisterTriggeredAbility(etbTrigger);

        // ----------------------------------------------------------------
        // Cycling {U/B} — CR 702.32. Routed through the shared
        // CyclingFactory primitive; the primitive appends the
        // DiscardSelfCost hand-zone gate (CR 702.32a) and the
        // CardCycledEvent publish (CR 702.32d) automatically.
        // ----------------------------------------------------------------
        CyclingFactory.Build(card, new ManaCostCost(CyclingCost), eventBus);

        return card;
    }
}
