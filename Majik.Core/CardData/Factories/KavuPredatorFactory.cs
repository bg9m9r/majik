using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Kavu Predator (Apocalypse / reprints, {1}{G}).
///
/// Creature — Kavu 2/2. Oracle text (Scryfall):
///   "Trample
///    Whenever an opponent gains life, put that many +1/+1 counters on this
///    creature."
///
/// ## Shape source
/// Kavu Predator is built in code (no JSON identity file) — same posture as
/// <see cref="VitoThornOfTheDuskRoseFactory"/>, whose "that much" lifegain
/// amount this card mirrors but in the OPPONENT-gains-life direction. It is the
/// first card to exercise the declarative-sibling helper
/// <see cref="Triggers.OnLifeGainedByOpponent"/> (the opponent-scoped mirror of
/// <see cref="Triggers.OnLifeGainedByPlayer"/>); the matching JSON variant is
/// <c>whenever_an_opponent_gains_life</c>
/// (<see cref="Majik.Core.CardData.Definitions.WheneverAnOpponentGainsLifeTriggerDef"/>).
///
/// ## Implemented (v1)
/// - 2/2 Creature — Kavu (CR 205.3m) at {1}{G}, owner / controller wired.
/// - <b>Trample (CR 702.19)</b>: <see cref="KeywordAbility"/> marker.
/// - <b>Lifegain-punish trigger (CR 603.6a / CR 119.3 / CR 109.5 / CR 603.7)</b>:
///   "Whenever an opponent gains life, put that many +1/+1 counters on this
///   creature." Wired via <see cref="Triggers.OnLifeGainedByOpponent"/>
///   consuming <see cref="LifeChangedEvent"/> filtered to a NON-controller
///   player (every other player is an opponent, CR 102.2) AND a
///   strictly-positive delta (life *gain*, not loss). The "that many" amount
///   is the firing's own <see cref="TriggeredAbility.TriggeringAmount"/>; that
///   many <see cref="CounterType.PlusOnePlusOne"/> counters go on this creature
///   via <see cref="CountersService.Add"/> (so Hardened Scales /
///   Doubling-Season replacements observe the placement, CR 614).
/// </summary>
[CardName("Kavu Predator")]
public static class KavuPredatorFactory
{
    public const string CardName = "Kavu Predator";
    public const string PrintedManaCost = "{1}{G}";
    public const int Power = 2;
    public const int Toughness = 2;

    /// <summary>
    /// Construct Kavu Predator with no live runtime services. The lifegain-punish
    /// trigger is attached for shape inspection (not registered with a
    /// <see cref="TriggerManager"/>). Suitable for shape / dispatcher tests.
    /// </summary>
    public static Creature Create(Player owner) =>
        Create(owner, eventBus: null, triggers: null, replacements: null);

    /// <summary>
    /// Construct Kavu Predator. <paramref name="eventBus"/> is the bus the
    /// counter placement is announced on outside a game. When
    /// <paramref name="triggers"/> is supplied the trigger is registered for
    /// bus-driven firing. When <paramref name="replacements"/> is supplied the
    /// counter placement is routed so CR 614 replacements can rewrite the count.
    /// </summary>
    public static Creature Create(
        Player owner,
        IEventBus? eventBus,
        TriggerManager? triggers,
        ReplacementBus? replacements = null)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: CardName,
            manaCost: PrintedManaCost,
            power: Power,
            toughness: Toughness,
            subtypes: new[] { CardSubtype.Kavu });

        card.SetOwner(owner);
        card.SetController(owner);

        // ----------------------------------------------------------------
        // Trample — CR 702.19.
        // ----------------------------------------------------------------
        card.AddAbility(new KeywordAbility("Trample", card, owner));

        // ----------------------------------------------------------------
        // Lifegain-punish trigger — CR 603.6a / 119.3 / 109.5 / 603.7.
        //   "Whenever an opponent gains life, put that many +1/+1 counters
        //    on this creature."
        // Triggers.OnLifeGainedByOpponent filters LifeChangedEvent to a
        // non-controller player AND NewLife > PreviousLife. Resolution: place
        // this firing's amount of +1/+1 counters on this creature.
        // ----------------------------------------------------------------
        TriggeredAbility? punishTrigger = null;

        var counterEffect = Effect.WithContext(
            $"{CardName}: put that many +1/+1 counters on this creature",
            rc =>
            {
                var amount = punishTrigger?.TriggeringAmount ?? 0;
                if (amount <= 0) return;
                CountersService.Add(card, CounterType.PlusOnePlusOne, amount, ResolvingGame.Replacements(rc, replacements), ResolvingGame.EventBus(rc, eventBus));
            });

        punishTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: Triggers.OnLifeGainedByOpponent(owner),
            effects: new IEffect[] { counterEffect },
            activeZones: new[] { ZoneType.Battlefield });

        card.AddAbility(punishTrigger);
        triggers?.RegisterTriggeredAbility(punishTrigger);

        return card;
    }

    /// <summary>
    /// Test hook — stamp the pending "that many" amount on
    /// <paramref name="kavu"/> directly. Shape-only tests use this to assert the
    /// counter body without a life change.
    /// </summary>
    public static void SetPendingGainAmount(Creature kavu, int amount)
    {
        ArgumentNullException.ThrowIfNull(kavu);
        kavu.Abilities.OfType<TriggeredAbility>()
            .Single(a => a.Condition.EventType == typeof(LifeChangedEvent))
            .SetTriggeringAmount(amount);
    }
}
