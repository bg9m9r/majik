using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Matter Reshaper (Oath of the Gatewatch, {2}{C}).
///
/// Creature — Eldrazi 3/2. Oracle text (Scryfall, verified):
///   "When this creature dies, reveal the top card of your library. You may
///    put that card onto the battlefield if it's a permanent card with mana
///    value 3 or less. Otherwise, put that card into your hand."
///
/// #4370 — the "you may" is asked of the trigger's controller as it resolves
/// (CR 603.5, 608.2d); a no puts the card into the hand (ruling 2016-01-22).
/// The controller is the one who controlled it when it died (CR 603.3a).
///
/// ## Implemented (v1)
/// - 3/2 Creature — Eldrazi at {2}{C}.
/// - <b>Dies trigger (CR 603.6c / CR 700.4)</b>: Battlefield → Graveyard
///   <see cref="CardMovedEvent"/> filtered to this card. Active zones =
///   {Battlefield, Graveyard} so the trigger still matches once the card
///   has been moved to the graveyard by <see cref="ZoneService"/> prior
///   to the <see cref="CardMovedEvent"/> publish (mirrors Wurmcoil
///   Engine's dies-trigger active-zones posture; CR 603.6d "looks back").
/// - On resolution:
///   1. Peek the controller's top library card (CR 701.16 — reveal).
///      A <see cref="CardRevealedEvent"/> is published when an
///      <see cref="IEventBus"/> is supplied so portal / log subscribers
///      can flash the card.
///   2. Branch on the card's printed type set + mana value:
///      <list type="bullet">
///        <item>Permanent card (Creature / Artifact / Enchantment / Land /
///              Planeswalker — CR 110.4a — excludes Instant + Sorcery)
///              AND mana value &lt;= 3 → Library → Battlefield under the
///              dying card's controller (CR 121 — the dies trigger is
///              controlled by Matter Reshaper's controller; the "put it
///              onto the battlefield" half routes the new permanent under
///              that same controller per CR 110.2a — the new object's
///              controller is the player who put it there).</item>
///        <item>Otherwise (nonpermanent OR mana value &gt;= 4) →
///              Library → Hand.</item>
///      </list>
///   3. Empty library → no-op (no reveal, no zone move).
/// - Zone moves route through <see cref="ZoneService.MoveCard"/> when
///   supplied so the resulting <see cref="CardMovedEvent"/>s fire
///   replacement / ETB triggers downstream (Containment Priest /
///   Tormod's Crypt / etc.). When the service is null the move is a raw
///   zone shuffle — suitable for shape tests.
///
/// ## Wiring overloads
/// - <see cref="Create(Player)"/> — shape only. Trigger attached for shape
///   observability; not registered with any <see cref="TriggerManager"/>;
///   zone moves on resolution use raw zone manipulation. Suitable for
///   dispatcher / structural tests.
/// - <see cref="Create(Player, ZoneService?, IEventBus?, TriggerManager?)"/>
///   — fully wired. Trigger registers with <paramref name="triggers"/>;
///   reveal publishes through <paramref name="eventBus"/>; zone moves
///   route through <paramref name="zones"/>.
///
/// ## Deferred (v1 gaps)
/// - <b>Mana value of cards with {X}</b>: the printed mana value of a card
///   in the library is computed from its mana cost; {X} contributes 0 per
///   CR 202.3b. The reveal reads <see cref="ManaCost.TotalValue"/> which
///   already treats X as 0 — correct for the library-reveal context
///   (PendingCastX is only stamped on cards mid-cast).
/// - <b>Reveal duration</b>: per CR 701.16 the card stays revealed until
///   the effect that revealed it stops applying. v1 emits the event once
///   and immediately commits the chosen zone move; clients are expected
///   to render the reveal as a transient flash (same posture as Dark
///   Confidant).
/// </summary>
[CardName("Matter Reshaper")]
public static class MatterReshaperFactory
{
    public const string CardName = "Matter Reshaper";
    public const string PrintedManaCost = "{2}{C}";
    public const int Power = 3;
    public const int Toughness = 2;

    /// <summary>
    /// Construct Matter Reshaper with no live wiring. The dies trigger is
    /// attached for shape observability; not registered with any
    /// <see cref="TriggerManager"/>; the reveal/zone-move uses raw zone
    /// manipulation. Suitable for shape / dispatcher tests.
    /// </summary>
    public static Creature Create(Player owner) =>
        Create(owner, zones: null, eventBus: null, triggers: null);

    /// <summary>
    /// Construct Matter Reshaper with optional runtime services.
    /// </summary>
    /// <param name="owner">Card owner / initial controller.</param>
    /// <param name="zones">When supplied, reveal-then-place zone moves
    /// route through <see cref="ZoneService.MoveCard"/> so
    /// <see cref="CardMovedEvent"/> publishes for downstream ETB triggers
    /// (Soul Warden, Containment Priest, etc.).</param>
    /// <param name="eventBus">When supplied, the reveal step publishes a
    /// <see cref="CardRevealedEvent"/>.</param>
    /// <param name="triggers">When supplied, the dies trigger registers
    /// so a qualifying <see cref="CardMovedEvent"/> automatically queues
    /// it on the stack (CR 603.2).</param>
    public static Creature Create(
        Player owner,
        ZoneService? zones,
        IEventBus? eventBus,
        TriggerManager? triggers)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: CardName,
            manaCost: PrintedManaCost,
            power: Power,
            toughness: Toughness,
            subtypes: new[] { CardSubtype.Eldrazi });

        card.SetOwner(owner);
        card.SetController(owner);

        // ----------------------------------------------------------------
        // Dies trigger — CR 603.6c / CR 700.4.
        //   "When this creature dies, reveal the top card of your library.
        //    You may put that card onto the battlefield if it's a permanent
        //    card with mana value 3 or less. Otherwise, put that card into
        //    your hand."
        //
        // ActiveZones = {Battlefield, Graveyard} — same posture as Wurmcoil
        // Engine: the trigger's zone-guard must still match after ZoneService
        // has moved the card to the graveyard before publishing the
        // CardMovedEvent.
        //
        // "You" is the trigger's controller: the player who controlled Matter
        // Reshaper when it died (CR 603.3a, read from last-known information,
        // CR 603.10a), stamped on the ability by the condition so a stolen
        // Matter Reshaper reveals its controller's library, not its owner's.
        // ----------------------------------------------------------------
        var diesCondition = new EventTriggerCondition<CardMovedEvent>((e, ability) =>
        {
            if (!ReferenceEquals(e.DepartedCard, card) || e.FromZone != ZoneType.Battlefield || e.ToZone != ZoneType.Graveyard)
                return false;
            if (ability is TriggeredAbility ta) ta.SetTriggeringPlayer(e.LkiController ?? owner);
            return true;
        });

        var diesEffect = new Effect(
            $"{CardName}: reveal the top card; you may put a permanent card with mana value 3 or less onto the battlefield, else it goes to your hand",
            rc => RevealAndPlaceAsync(rc.TriggeringPlayer ?? rc.Controller, rc,
                ResolvingGame.Zones(rc, zones), ResolvingGame.EventBus(rc, eventBus)));

        var diesTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: diesCondition,
            effects: new IEffect[] { diesEffect },
            // ActiveZones = Battlefield + Graveyard (Wurmcoil posture) so
            // the trigger still matches after ZoneService has stamped the
            // card's Zone = Graveyard before publishing the CardMovedEvent.
            activeZones: new[] { ZoneType.Battlefield, ZoneType.Graveyard });

        card.AddAbility(diesTrigger);
        triggers?.RegisterTriggeredAbility(diesTrigger);

        return card;
    }

    /// <summary>
    /// Resolve the dies trigger for <paramref name="you"/>, its controller.
    /// CR 701.16 — reveal the top card. CR 603.5, 608.2d — "you may" is the
    /// controller's choice as the ability resolves, asked through the
    /// resolving context's seat. Ruling (2016-01-22): if the card is a
    /// permanent card with mana value 3 or less and you don't put it onto the
    /// battlefield, you put it into your hand.
    /// </summary>
    private static async ValueTask RevealAndPlaceAsync(Player you, ResolutionContext rc, ZoneService? zones, IEventBus? eventBus)
    {
        var top = you.Zones.Library.GetCards().FirstOrDefault();
        if (top == null) return; // CR 701.16 — nothing to reveal.

        eventBus?.Publish(new CardRevealedEvent(top, you, ZoneType.Library, CardName));

        // CR 110.4a — a permanent card has a permanent type; CR 202.3b — {X} counts 0 off the stack.
        var isPermanent = top.HasType(CardType.Artifact) || top.HasType(CardType.Creature)
            || top.HasType(CardType.Enchantment) || top.HasType(CardType.Land)
            || top.HasType(CardType.Planeswalker);
        var qualifies = isPermanent && ManaCost.Parse(top.ManaCost ?? string.Empty).TotalValue <= 3;

        var toBattlefield = false;
        if (qualifies)
        {
            var agent = rc.AgentFor(you);
            // No seat to ask (a shape-only build): the card's upside is taken.
            toBattlefield = agent == null || await agent.ChooseOptionalAsync(
                $"{CardName}: put {top.Name} onto the battlefield?", BotIntent.CheatIntoPlay, CardName, rc.Ct).ConfigureAwait(false);
        }
        var destination = toBattlefield ? ZoneType.Battlefield : ZoneType.Hand;

        if (zones != null)
        {
            // CR 110.2a — it enters under the player who put it there.
            await zones.MoveCardAsync(top, ZoneType.Library, destination, rc,
                toBattlefield ? you : null).ConfigureAwait(false);
            return;
        }

        // Raw zone manipulation — shape-only path.
        you.Zones.Library.RemoveCard(top);
        if (toBattlefield)
        {
            you.Zones.Battlefield.AddCard(top);
            if (top is Permanent perm)
            {
                perm.SetController(you);
                perm.MarkEnteredBattlefield();
            }
        }
        else
        {
            you.Zones.Hand.AddCard(top);
        }
        top.SetZone(destination);
    }
}
