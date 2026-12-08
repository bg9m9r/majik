using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Zones;
using Majik.Core.Primitives;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Territorial Kavu (Modern Horizons 2, {R}{G}).
///
/// Creature — Kavu, printed */*. Oracle text:
///   "Domain — Territorial Kavu's power and toughness are each equal to the
///    number of basic land types among lands you control.
///    Whenever this creature attacks, choose one — Discard a card. If you do,
///    draw a card. / Exile up to one target card from a graveyard."
///
/// ## Implementation
///
/// ### Part 1 — Domain size (CR 604.3 / 207.2c)
///
/// A characteristic-defining ability, the card's own
/// (<see cref="CharacteristicPowerToughness"/>): it works in every zone, applies
/// in layer 7a on the battlefield (CR 613.4a) and reads layer-4 land retypes.
///
/// ### Part 2 — Attack trigger loot (CR 508.1f / CR 603.1)
///
/// "Whenever Territorial Kavu attacks, you may discard a card. If you do,
/// draw a card." This is a loot on attack — the discard and the draw are
/// both optional (the "you may discard; if you do, draw" framing means
/// neither fires if the controller has an empty hand).
///
/// Wired via <see cref="Triggers.OnAttackSelf"/> against
/// <see cref="CreatureAttacksEvent"/>. On resolution:
/// - If the controller has a card in hand: discard the first card
///   (v1 deterministic; CR 701.16a agent-driven choice deferred — same
///   posture as <see cref="PsychicFrogFactory"/> / Faithless Looting),
///   then draw one.
/// - If the controller has no cards in hand: no-op (CR 101.3 — "you may"
///   + "if you do" binds both halves; neither fires without a card to
///   discard).
/// - Empty library on the draw step: <see cref="Player.MarkTriedToDrawFromEmptyLibrary"/>
///   (CR 704.5b / 120.3).
///
/// ## Deferred (v1 gaps)
/// - <b>Discard prompt</b>: v1 deterministically discards the first card
///   in hand; agent-driven "choose which card to discard" deferred behind
///   the same gate as Liliana / Faithless Looting / Psychic Frog.
/// - <b>"You may" prompt on the attack trigger</b>: v1 always takes the
///   loot when a card is available; an explicit yes/no prompt is deferred.
/// </summary>
[CardName("Territorial Kavu")]
public static class TerritorialKavuFactory
{
    public const string CardName = "Territorial Kavu";
    public const string PrintedManaCost = "{R}{G}"; // CR 202.1

    /// <summary>Build the card, with its characteristic-defining ability. The
    /// triggered abilities register with the supplied services when given.</summary>
    public static Creature Create(
        Player owner,
        TriggerManager? triggers = null)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: CardName,
            manaCost: PrintedManaCost,
            power: 0,
            toughness: 0,
            subtypes: new[] { CardSubtype.Kavu });

        card.SetOwner(owner);
        card.SetController(owner);

        // CR 604.3 — characteristic-defining ability: the card's own, in every zone.
        card.DefinePowerToughness(CharacteristicPowerToughness.Each(ctx => ctx.Domain));

        // ----------------------------------------------------------------
        // Part 2 — Attack trigger loot. CR 508.1f / CR 603.1.
        //   "Whenever Territorial Kavu attacks, you may discard a card.
        //    If you do, draw a card."
        // v1 deterministic: discard first card in hand (if any), then draw.
        // Empty hand → no-op. Empty library on draw →
        // MarkTriedToDrawFromEmptyLibrary (CR 704.5b / 120.3).
        // Mirrors PsychicFrogFactory loot shape.
        // ----------------------------------------------------------------
        var lootEffect = new Effect(
            $"{CardName}: attack trigger — discard a card, then draw a card",
            () =>
            {
                // "You may discard a card. If you do, draw a card."
                // Both halves are conditional on having a card in hand.
                var pick = owner.Zones.Hand.GetCards().FirstOrDefault();
                if (pick == null) return; // no card in hand → no-op

                // Discard (hand → graveyard). v1 first-card-in-hand pick
                // (CR 701.16a — agent-driven choice deferred).
                owner.Zones.Hand.RemoveCard(pick);
                owner.Zones.Graveyard.AddCard(pick);

                // Draw one card. Empty library stamps loss condition
                // (CR 704.5b / 120.3).
                var top = owner.Zones.Library.GetCards().FirstOrDefault();
                if (top == null)
                {
                    owner.MarkTriedToDrawFromEmptyLibrary();
                    return;
                }
                Fx.CompleteDraw(owner, top);
            });

        var attackTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: Triggers.OnAttackSelf(card),
            effects: new IEffect[] { lootEffect },
            activeZones: new[] { ZoneType.Battlefield });

        card.AddAbility(attackTrigger);
        triggers?.RegisterTriggeredAbility(attackTrigger);

        return card;
    }

    // -----------------------------------------------------------------------
    // DomainPumpStaticEffect — Layer 7c live-count self-pump.
    // -----------------------------------------------------------------------


    // -----------------------------------------------------------------------
    // DomainPumpLifecycle — ETB/LTB wiring for the Domain pump effect.
    // -----------------------------------------------------------------------

}
