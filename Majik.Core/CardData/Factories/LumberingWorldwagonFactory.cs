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
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Lumbering Worldwagon (Edge of Eternities, {2}{G}).
///
/// Artifact — Vehicle, printed P/T */4. Oracle text (Scryfall, verified):
///   "This Vehicle's power is equal to the number of lands you control.
///    Whenever this Vehicle enters or attacks, you may search your library for
///    a basic land card, put it onto the battlefield tapped, then shuffle.
///    Crew 4"
///
/// ## Shape source
/// Card identity (name, {2}{G}, */4, Artifact + Creature shell, Vehicle
/// subtype) is loaded from <c>Majik.Core/CardData/Cards/lumbering-worldwagon.json</c>
/// via <see cref="CardDefinitionLoader.FromEmbeddedResource"/> and built
/// through <see cref="CardDefinitionFactory"/> — the same JSON-driven Vehicle
/// shape as <see cref="CryptcallerChariotFactory"/> / Cultivator's Caravan.
/// The CDA P/T + the enter/attack tutor are layered on in code (the JSON
/// ability schema expresses neither a CDA nor a "search → battlefield tapped"
/// effect).
///
/// ## Implemented (v1)
/// - <b>Artifact — Vehicle */4 at {2}{G}.</b> The Vehicle shell is a
///   <see cref="Creature"/> with <see cref="CardType.Artifact"/> stamped
///   (CR 301.1 / 302.1 — the "Artifact Vehicle" multi-type pattern; the
///   printed power is <c>*</c>, seeded 0 per CR 208.2c and overwritten by the
///   Layer-7a CDA, toughness is the fixed printed 4). <see cref="CrewCost"/>
///   surfaces Crew 4 so callers route through
///   <see cref="CardData.Vehicles.CrewAction.Crew"/> — the same structural
///   crew posture as <see cref="EsikasChariotFactory"/> /
///   <see cref="CryptcallerChariotFactory"/> (no activated-ability surface
///   yet; the engine's <c>CrewAction</c> is invoked directly by tests / bots,
///   and once crewed the 4 base toughness ships through
///   <see cref="VehicleCrewEffect"/>).
///
/// CR 604.3 — the characteristic-defining ability is the card's own
/// (<see cref="CharacteristicPowerToughness"/>), declared in <c>Create</c>: it
/// works in every zone, and on the battlefield applies in layer 7a
/// (CR 613.4a).
///
/// ## Deferred (v1)
/// - "You may" auto-accepts (the search consults the agent, which may decline
///   the pick) — consistent with the tutor factory family.
/// - Tutored basic moves Library → Battlefield without a reveal event — same
///   gap as every tutor factory.
/// - Vehicle-as-non-creature off the battlefield: the shell is a
///   <see cref="Creature"/>, the standard v1 Vehicle simplification.
/// </summary>
[CardName("Lumbering Worldwagon")]
public static class LumberingWorldwagonFactory
{
    public const string CardName = "Lumbering Worldwagon";

    /// <summary>JSON slug for the embedded card definition.</summary>
    public const string Slug = "lumbering-worldwagon";

    /// <summary>Crew cost (CR 702.122) — total tapped power ≥ 4 crews it.</summary>
    public const int CrewCost = 4;

    /// <summary>Vehicle base toughness, shipped through VehicleCrewEffect once crewed.</summary>
    public const int VehicleToughness = 4;

    private static readonly CardDefinition Definition =
        CardDefinitionLoader.FromEmbeddedResource(Slug);

    /// <summary>Build the card, with its characteristic-defining ability. The
    /// triggered abilities register with the supplied services when given.</summary>
    public static Creature Create(
        Player owner,
        TriggerManager? triggers = null)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = (Creature)CardDefinitionFactory.Build(Definition, owner);
        card.SetOwner(owner);
        card.SetController(owner);

        // CR 604.3 — characteristic-defining ability: the card's own, in every zone.
        card.DefinePowerToughness(new CharacteristicPowerToughness(
            Power: ctx => ctx.PermanentsYouControl(CardType.Land).Count()));

        // ----------------------------------------------------------------
        // Enter-or-attack tutor — CR 603.1 / 603.6a (enters) + 508.1f
        // (attacks). "Whenever this Vehicle enters or attacks, you may search
        // your library for a basic land card, put it onto the battlefield
        // tapped, then shuffle." Two triggered abilities share one resolve
        // body (the Solemn Simulacrum tutor body).
        // ----------------------------------------------------------------
        IEffect MakeTutorEffect(string trigger) => new Effect(
            $"{CardName} {trigger}: search a basic land -> battlefield tapped, then shuffle",
            async ctx =>
            {
                var controller = card.Controller ?? owner;
                await TutorOneBasicToBattlefieldTappedAsync(controller, ctx).ConfigureAwait(false);
            });

        var enterTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: Triggers.OnEnterBattlefieldSelf(card),
            effects: new[] { MakeTutorEffect("enters") },
            // CR 113.6 — functions only from the battlefield.
            activeZones: new[] { ZoneType.Battlefield });

        card.AddAbility(enterTrigger);
        triggers?.RegisterTriggeredAbility(enterTrigger);

        var attackTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: Triggers.OnAttackSelf(card),
            effects: new[] { MakeTutorEffect("attacks") },
            activeZones: new[] { ZoneType.Battlefield });

        card.AddAbility(attackTrigger);
        triggers?.RegisterTriggeredAbility(attackTrigger);

        return card;
    }

    /// <summary>
    /// Count "lands you control" among the supplied cards (CR 604.3). Pure
    /// helper exposed for tests; mirrors the closure baked into the live CDA.
    /// </summary>
    public static int CountLands(IEnumerable<ICard> cards)
    {
        ArgumentNullException.ThrowIfNull(cards);
        return cards.Count(c => c.HasType(CardType.Land));
    }

    /// <summary>
    /// Search <paramref name="player"/>'s library for ONE basic land card
    /// (CR 305.6 — Basic supertype + Land card type), consult the agent (which
    /// may decline; deterministic first-basic fallback when no agent), move the
    /// pick to the battlefield with the printed "tapped" rider applied after
    /// the move (CR 701.18), then shuffle once (CR 701.20a). Mirrors
    /// <see cref="SolemnSimulacrumFactory"/>.
    /// </summary>
    private static async ValueTask TutorOneBasicToBattlefieldTappedAsync(Player player, ResolutionContext ctx)
    {
        bool IsBasicLand(ICard c) =>
            c.HasType(CardType.Land) && c.HasSupertype(CardSupertype.Basic);

        var agent = ctx.AgentFor(player);

        var candidates = player.Zones.Library.GetCards().Where(IsBasicLand).ToList();
        ICard? pick = null;
        if (candidates.Count > 0)
        {
            pick = agent != null
                ? await agent.ChooseLibraryPickAsync(ctx.Game, candidates,
                        "basic land card to put onto the battlefield tapped")
                    .ConfigureAwait(false)
                : candidates[0];
        }

        if (pick != null)
        {
            var zones = ZoneServiceRegistry.Get(player);
            if (zones != null)
            {
                zones.MoveCard(pick, ZoneType.Library, ZoneType.Battlefield, player);
                if (pick is Permanent perm && !perm.IsTapped) perm.Tap();
            }
            else
            {
                player.Zones.Library.RemoveCard(pick);
                player.Zones.Battlefield.AddCard(pick);
                pick.SetZone(ZoneType.Battlefield);
                pick.SetController(player);
                if (pick is Permanent { IsTapped: false } perm) perm.Tap();
            }
        }

        // CR 701.20a — shuffle once after the search, even when zero cards
        // were found (the search still happened).
        LibraryShuffle.ShuffleLibrary(player, Slug);
    }

}
