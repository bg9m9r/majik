using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.Services;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Lumra, Bellow of the Woods (Bloomburrow,
/// {4}{G}{G}). Legendary Creature — Elemental Bear, printed P/T */*.
/// Oracle text (verified against Scryfall 2026-06-24):
///   "Vigilance, reach
///    Lumra's power and toughness are each equal to the number of lands you
///    control.
///    When Lumra enters, mill four cards. Then return all land cards from
///    your graveyard to the battlefield tapped."
///
/// The base shape (name, Legendary supertype, Creature, Elemental + Bear
/// subtypes, {4}{G}{G}, printed 0/0 placeholder for the */* CDA) is
/// materialised from the embedded JSON definition
/// (<c>lumra-bellow-of-the-woods.json</c>) via
/// <see cref="CardDefinitionLoader.FromEmbeddedResource"/> +
/// <see cref="CardDefinitionFactory.Build"/>. Vigilance, Reach, the
/// characteristic-defining P/T, and the ETB trigger are layered on here — the
/// JSON <c>AbilityDefinition</c> schema doesn't express keyword markers, CDA
/// P/T, or ETB triggers (same posture as
/// <see cref="AdelineResplendentCatharFactory"/>).
///
/// ## Implemented (v1)
///
/// - <b>Vigilance (CR 702.21) + Reach (CR 702.17)</b> — two
///   <see cref="KeywordAbility"/> markers so <c>ICard.Abilities</c> reflects
///   the printed line and Scryfall keyword parsing matches. Combat reads them
///   off the keyword set.
///
/// CR 604.3 — the characteristic-defining ability is the card's own
/// (<see cref="CharacteristicPowerToughness"/>), declared in <c>Create</c>: it
/// works in every zone, and on the battlefield applies in layer 7a
/// (CR 613.4a).
///
/// - <b>"When Lumra enters, mill four cards. Then return all land cards from
///   your graveyard to the battlefield tapped." (CR 603.6a)</b> — a
///   <see cref="TriggeredAbility"/> gated on
///   <see cref="Triggers.OnEnterBattlefieldSelf"/>. On resolution it first
///   mills four (<see cref="Fx.Mill"/>, CR 701.13 — top four of the
///   controller's library to their graveyard), THEN snapshots every land card
///   in the controller's graveyard and returns each to the battlefield via
///   <see cref="Fx.ReturnFromGraveyardToBattlefield"/> (ZoneService-routed so
///   ETB triggers fire, CR 603.6a) and taps it (CR 701 — "tapped"). The mill
///   happens BEFORE the return, so lands milled by this very trigger are
///   included in the return set (the printed "Then" sequencing — CR 608.2).
///   The live <see cref="ZoneService"/> is fetched from
///   <see cref="ZoneServiceRegistry"/> at resolution so the prod-routed build
///   reanimates through the real zone service without a captured dependency.
/// </summary>
[CardName("Lumra, Bellow of the Woods")]
public static class LumraBellowOfTheWoodsFactory
{
    public const string CardName = "Lumra, Bellow of the Woods";
    public const string Slug = "lumra-bellow-of-the-woods";

    /// <summary>Granted keyword — CR 702.21 Vigilance.</summary>
    public const string Vigilance = "Vigilance";

    /// <summary>Granted keyword — CR 702.17 Reach.</summary>
    public const string Reach = "Reach";

    /// <summary>Cards milled by the ETB trigger (CR 701.13).</summary>
    public const int MillCount = 4;

    /// <summary>Build the card, with its characteristic-defining ability. The
    /// triggered abilities register with the supplied services when given.</summary>
    public static Creature Create(
        Player owner,
        TriggerManager? triggers = null)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Base shape from the embedded JSON definition (name, Legendary,
        // Creature, Elemental + Bear, {4}{G}{G}; printed P/T seeded 0/0). No
        // abilities in the JSON — all of them layered on below.
        var definition = CardDefinitionLoader.FromEmbeddedResource(Slug);
        var card = (Creature)CardDefinitionFactory.Build(definition, owner);
        card.SetOwner(owner);
        card.SetController(owner);

        // CR 702.21 / CR 702.17 — Vigilance + Reach keyword markers.
        card.AddAbility(new KeywordAbility(Vigilance, card, owner));
        card.AddAbility(new KeywordAbility(Reach, card, owner));

        // CR 604.3 — characteristic-defining ability: the card's own, in every zone.
        card.DefinePowerToughness(CharacteristicPowerToughness.Each(
            ctx => ctx.PermanentsYouControl(CardType.Land).Count()));

        // CR 603.6a — "When Lumra enters, mill four cards. Then return all land
        // cards from your graveyard to the battlefield tapped."
        var etbEffect = new Effect(
            $"{CardName}: mill {MillCount}, then return all land cards from your graveyard to the battlefield tapped",
            ctx =>
            {
                ResolveEtb(card, owner);
                return ValueTask.CompletedTask;
            });

        var etb = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: Triggers.OnEnterBattlefieldSelf(card),
            effects: new IEffect[] { etbEffect },
            // CR 113.6 — functions only from the battlefield.
            activeZones: new[] { ZoneType.Battlefield });

        card.AddAbility(etb);
        triggers?.RegisterTriggeredAbility(etb);

        return card;
    }

    /// <summary>
    /// Count "lands you control" among the supplied cards. Pure helper exposed
    /// for tests; mirrors the closure baked into the live CDA.
    /// </summary>
    public static int CountLands(IEnumerable<ICard> cards)
    {
        ArgumentNullException.ThrowIfNull(cards);
        return cards.Count(c => c.HasType(CardType.Land));
    }

    /// <summary>
    /// Resolve the ETB trigger: mill four, then return every land card from the
    /// controller's graveyard to the battlefield tapped (CR 603.6a / 701.13).
    /// Exposed for tests; mirrors the closure baked into the live trigger.
    /// </summary>
    public static void ResolveEtb(Creature card, Player owner)
    {
        var controller = card.Controller ?? owner;

        // CR 701.13 — mill four (top four of controller's library to graveyard).
        Fx.Mill(controller, MillCount);

        // "Then return all land cards from your graveyard to the battlefield
        // tapped." Snapshot the land cards up front (the move mutates the
        // graveyard in place). The mill already ran, so freshly-milled lands are
        // part of this set (CR 608.2 — resolved as printed, in order).
        var zones = ZoneServiceRegistry.Get(controller);
        var lands = controller.Zones.Graveyard.GetCards()
            .Where(c => c.HasType(CardType.Land))
            .ToList();

        foreach (var land in lands)
        {
            Fx.ReturnFromGraveyardToBattlefield(land, controller, zones);
            // CR 701 — the returned permanents enter tapped.
            if (land is Permanent perm && perm.Zone == ZoneType.Battlefield)
            {
                perm.Tap();
            }
        }
    }

}
