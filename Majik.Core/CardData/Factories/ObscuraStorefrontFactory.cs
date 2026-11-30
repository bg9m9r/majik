using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.Services;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Obscura Storefront — Streets of New Capenna common "storefront" land cycle
/// (the Obscura / Esper member).
///
/// Oracle (verified against Scryfall 2026-06-14):
///   <c>When this land enters, sacrifice it. When you do, search your library
///      for a basic Plains, Island, or Swamp card, put it onto the battlefield
///      tapped, then shuffle and you gain 1 life.</c>
///
/// ## Shape
/// Card identity (a nonbasic Land with no supertype/subtype, producing no mana
/// on its own; CR 305.6) is loaded from
/// <c>Majik.Core/CardData/Cards/obscura-storefront.json</c> via
/// <see cref="CardDefinitionFactory"/> — same posture as
/// <see cref="FabledPassageFactory"/>.
///
/// The behaviour is a single ETB triggered ability (CR 603.6a — "When this land
/// enters") attached in code, because the declarative
/// <see cref="EffectDefinition"/> union does not model "sacrifice this
/// permanent" as an EFFECT (it only models <c>sacrifice_self</c> as an
/// activation COST). The printed text is two linked abilities — the ETB
/// "sacrifice it" and the reflexive "When you do, search …" (CR 603.12) — and
/// they are modelled as two: the ETB trigger sacrifices the land (inside the
/// resolve closure, the <see cref="FabledPassageFactory"/> idiom) and, only if
/// it was sacrificed, fires the reflexive tutor + lifegain trigger.
///
/// ## Implemented (v1)
/// - Land identity (no supertype, no subtypes — produces no mana on its own;
///   CR 305.6).
/// - ETB triggered ability (CR 603.6a): sacrifice this land (CR 701.21;
///   mandatory). "When you do" is a separate reflexive trigger (CR 603.12,
///   <see cref="ReflexiveTrigger"/>) that triggers only if the land was
///   actually sacrificed and goes on the stack the next time a player would
///   receive priority: search the controller's library for a basic Plains,
///   Island, or Swamp card (CR 205.4a — Basic supertype + the P/I/S land
///   subtypes), put it onto the battlefield tapped (CR 614), then shuffle
///   (CR 701.20a) and gain 1 life (CR 119.3).
/// - Self-sacrifice inlined in the resolve closure (same trick as
///   <see cref="FabledPassageFactory"/> / Terramorphic Expanse) because
///   <see cref="Primitives.Fx"/>'s sacrifice helpers move the land to its
///   owner's graveyard directly.
/// - Library → Battlefield routed through <see cref="ZoneServiceRegistry"/> so
///   ETB-tapped replacements (snow basics) and CardMovedEvent subscribers
///   (Amulet of Vigor untap, bounce-land ETB triggers) fire on the tutored
///   basic; the printed "tapped" rider is then applied per CR 305 / 614.
///
/// ## Deferred (v1 gaps — shared by every tutor factory)
/// - <b>Reveal event</b>: the tutored basic moves Library → Battlefield without
///   publishing a reveal event. Same gap as every tutor factory.
/// </summary>
[CardName("Obscura Storefront")]
public static class ObscuraStorefrontFactory
{
    public const string CardName = "Obscura Storefront";
    public const string Slug = "obscura-storefront";

    private static readonly CardDefinition Definition =
        CardDefinitionLoader.FromEmbeddedResource(Slug);

    /// <summary>The P/I/S land subtypes the tutor may fetch (CR 205.3).</summary>
    private static readonly CardSubtype[] FetchableSubtypes =
    {
        CardSubtype.Plains, CardSubtype.Island, CardSubtype.Swamp,
    };

    /// <summary>Life gained after the fetch (CR 119.3).</summary>
    private const int LifeGain = 1;

    public static Land Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var land = (Land)CardDefinitionFactory.Build(Definition, owner);

        // CR 603.6a (ETB trigger) + CR 603.12 (reflexive "when you do"). The
        // sacrifice is mandatory (no "you may"); the search is a separate
        // reflexive trigger that triggers only if the land was actually
        // sacrificed (it is not, if it already left the battlefield).
        var etbEffect = new Effect(
            "Obscura Storefront: sac self; when you do, tutor basic Plains/Island/Swamp to battlefield tapped, shuffle, gain 1 life",
            async ctx =>
            {
                var controller = land.Controller ?? land.Owner;
                if (controller == null) return;

                await ReflexiveTrigger.WhenYouDoAsync(ctx, controller, may: false,
                    question: string.Empty,
                    intent: BotIntent.None,
                    // CR 701.21 — "sacrifice it": this land to its owner's graveyard.
                    action: () => ValueTask.FromResult(SacrificeToOwnersGraveyard(land)),
                    trigger: () => ReflexiveTrigger.Create(land, controller,
                        "Search your library for a basic Plains, Island, or Swamp card, put it onto the battlefield tapped, then shuffle and you gain 1 life",
                        new IEffect[]
                        {
                            new Effect("Obscura Storefront: tutor basic, gain 1 life",
                                rc => TutorBasicThenGainLifeAsync(controller, rc)),
                        })).ConfigureAwait(false);
            });

        var etb = new TriggeredAbility(
            source: land,
            controller: owner,
            condition: Triggers.OnEnterBattlefieldSelf(land),
            effects: new IEffect[] { etbEffect });

        land.AddAbility(etb);
        return land;
    }

    /// <summary>CR 701.21 — sacrifice this land. Returns whether it was
    /// sacrificed (false when it already left the battlefield), which gates
    /// the reflexive trigger (CR 603.12).</summary>
    private static bool SacrificeToOwnersGraveyard(Land self)
    {
        var ownerOfSelf = self.Owner;
        if (ownerOfSelf == null) return false;
        if (self.Zone != ZoneType.Battlefield) return false;

        var holder = self.Controller ?? ownerOfSelf;
        holder.Zones.Battlefield.RemoveCard(self);
        ownerOfSelf.Zones.Graveyard.AddCard(self);
        self.SetZone(ZoneType.Graveyard);
        return true;
    }

    /// <summary>
    /// Search <paramref name="player"/>'s library for a basic Plains, Island, or
    /// Swamp card (CR 205.4a — Basic supertype + one of the P/I/S land
    /// subtypes), consult the agent to pick among candidates (falls back to the
    /// first deterministic match), move the chosen card to the battlefield, tap
    /// it (printed rider; CR 614), then shuffle (CR 701.20a) and gain 1 life
    /// (CR 119.3). The shuffle + lifegain happen whether or not a card was found
    /// (CR 701.20a).
    /// </summary>
    private static async ValueTask TutorBasicThenGainLifeAsync(Player player, ResolutionContext ctx)
    {
        var candidates = player.Zones.Library.GetCards()
            .Where(c => c.HasType(CardType.Land)
                && c.HasSupertype(CardSupertype.Basic)
                && FetchableSubtypes.Any(c.HasSubtype))
            .ToList();

        var pick = await LibrarySearch.PromptOnlyAsync(
            ctx, player, candidates, "basic Plains, Island, or Swamp card")
            .ConfigureAwait(false);

        if (pick != null)
        {
            var zones = ZoneServiceRegistry.Get(player);
            if (zones != null)
            {
                zones.MoveCard(pick, ZoneType.Library, ZoneType.Battlefield, player);
                if (pick is Permanent permTapped && !permTapped.IsTapped)
                {
                    permTapped.Tap();
                }
            }
            else
            {
                player.Zones.Library.RemoveCard(pick);
                player.Zones.Battlefield.AddCard(pick);
                pick.SetZone(ZoneType.Battlefield);
                pick.SetController(player);
                if (pick is Permanent perm)
                {
                    if (!perm.IsTapped) perm.Tap();
                }
            }
        }

        // CR 701.20a — shuffle whether or not a card was found.
        LibraryShuffle.ShuffleLibrary(player, Slug);

        // CR 119.3 — "and you gain 1 life", part of the same reflexive
        // resolution; happens regardless of whether the search found a card.
        Fx.GainLife(player, LifeGain);
    }
}
