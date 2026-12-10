using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Vile Aggregate (Battle for Zendikar, {2}{R}).
///
/// Creature — Eldrazi Drone (colorless — Devoid), printed P/T */5. Oracle
/// text (verified against Scryfall):
///   "Devoid (This card has no color.)
///    Vile Aggregate's power is equal to the number of colorless creatures
///    you control.
///    Trample
///    Ingest (Whenever this creature deals combat damage to a player, that
///    player exiles the top card of their library.)"
///
/// ## Shape source
/// Card identity (name, Creature — Eldrazi Drone, {2}{R}, 0/5 seed) is loaded
/// from <c>Majik.Core/CardData/Cards/vile-aggregate.json</c> via
/// <see cref="CardDefinitionLoader.FromEmbeddedResource"/> and built through
/// <see cref="CardDefinitionFactory"/>. Devoid, the Layer-7a power CDA,
/// Trample, and the Ingest combat-damage trigger are layered on in code — the
/// JSON <c>AbilityDefinition</c> schema doesn't express Devoid, CDAs, Trample,
/// or combat-damage triggers (same posture as
/// <see cref="NettleDroneFactory"/> / <see cref="WrithingChrysalisFactory"/>).
///
/// ## Implemented (v1)
/// - <b>Devoid (CR 702.114)</b> — stamped via <see cref="Card.SetDevoid"/> so
///   <see cref="CardColors.GetColors"/> returns empty regardless of the {R}
///   pip, plus a <see cref="KeywordAbility"/> marker. Same shape as
///   <see cref="NettleDroneFactory"/>. Note Vile Aggregate is itself
///   colorless, so it counts toward its own power.
/// CR 604.3 — the characteristic-defining ability is the card's own
/// (<see cref="CharacteristicPowerToughness"/>), declared in <c>Create</c>: it
/// works in every zone, and on the battlefield applies in layer 7a
/// (CR 613.4a).
/// - <b>Trample (CR 702.19)</b> — <see cref="KeywordAbility"/> marker read by
///   <see cref="Majik.Core.Combat.CombatAbilities.HasTrample"/> for the
///   excess-combat-damage rule. Same posture as
///   <see cref="AkoumWarriorFactory"/>.
/// - <b>Ingest (CR 702.115 / CR 510, CR 603.1)</b> — "Whenever this creature
///   deals combat damage to a player, that player exiles the top card of their
///   library." A <see cref="TriggeredAbility"/> over
///   <see cref="CombatDamageDealtEvent"/> filtered to this card as source and a
///   non-null <see cref="DamageDealtEvent.TargetPlayer"/>; resolution exiles
///   the top card of the damaged player's library (empty-library is a no-op —
///   CR 120.3, the loss-condition is an SBA, not this effect). Same
///   combat-damage-to-a-player shape as <see cref="RagavanNimblePilfererFactory"/>
///   minus the Treasure / may-cast grant.
/// </summary>
[CardName("Vile Aggregate")]
public static class VileAggregateFactory
{
    public const string CardName = "Vile Aggregate";
    public const string Slug = "vile-aggregate";
    public const int PrintedToughness = 5;

    public const string DevoidKeyword = "Devoid";
    public const string TrampleKeyword = "Trample";
    public const string IngestKeyword = "Ingest";

    /// <summary>Build the card, with its characteristic-defining ability. The
    /// triggered abilities register with the supplied services when given.</summary>
    public static Creature Create(
        Player owner,
        TriggerManager? triggers = null,
        ZoneService? zoneService = null)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Base shape from the embedded JSON definition (name, Creature,
        // Eldrazi + Drone subtypes, {2}{R}, 0/5 seed — the power CDA overwrites
        // the 0 when active; the 5 is the printed toughness).
        var definition = CardDefinitionLoader.FromEmbeddedResource(Slug);
        var card = (Creature)CardDefinitionFactory.Build(definition, owner);
        Permanent abilitySource = card;
        card.SetOwner(owner);
        card.SetController(owner);

        // CR 702.114 — Devoid. Stamp IsDevoid so CardColors.GetColors returns
        // empty despite the {R} pip; plus a keyword marker for ability scans.
        card.SetDevoid(true);
        card.AddAbility(new KeywordAbility(DevoidKeyword, card, owner));

        // CR 702.19 — Trample. Keyword marker read by CombatAbilities.HasTrample
        // for the excess-combat-damage assignment rule.
        card.AddAbility(new KeywordAbility(TrampleKeyword, card, owner));

        // CR 604.3 — characteristic-defining ability: the card's own, in every zone.
        card.DefinePowerToughness(new CharacteristicPowerToughness(
            Power: ctx => ctx.PermanentsYouControl(CardType.Creature).Count(CharacteristicContext.IsColorless)));

        // ----------------------------------------------------------------
        // Ingest — CR 702.115 / CR 510 / CR 603.1.
        //   "Whenever this creature deals combat damage to a player, that
        //    player exiles the top card of their library."
        // The predicate captures the damaged player off the event; the effect
        // exiles the top of that player's library (empty-library no-op —
        // CR 120.3). Same combat-damage-to-a-player shape as Ragavan minus the
        // Treasure / may-cast grant.
        // ----------------------------------------------------------------
        Player? capturedDamaged = null;

        var ingestEffect = Effect.WithContext(
            $"{CardName}: damaged player exiles the top card of their library (Ingest)",
            rc =>
            {
                var zoneServiceInPlay = ResolvingGame.Zones(rc, zoneService);
                var victim = capturedDamaged;
                if (victim == null) return;

                var top = victim.Zones.Library.GetCards().FirstOrDefault();
                if (top == null) return; // empty library — SBAs own the loss

                if (zoneServiceInPlay != null)
                {
                    zoneServiceInPlay.MoveCard(top, ZoneType.Library, ZoneType.Exile, victim);
                }
                else
                {
                    victim.Zones.Library.RemoveCard(top);
                    victim.Zones.Exile.AddCard(top);
                    top.SetZone(ZoneType.Exile);
                }
            });

        var ingestTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: new EventTriggerCondition<CombatDamageDealtEvent>((e, _) =>
            {
                if (!ReferenceEquals(e.Source, abilitySource)) return false;
                if (e.TargetPlayer == null) return false;
                capturedDamaged = e.TargetPlayer;
                return true;
            }),
            effects: new IEffect[] { ingestEffect },
            activeZones: new[] { ZoneType.Battlefield });

        card.AddAbility(ingestTrigger);
        triggers?.RegisterTriggeredAbility(ingestTrigger);

        return card;
    }

    /// <summary>
    /// Pure helper: count the colorless creatures among the supplied controlled
    /// permanents (CR 105.2c — colorless == empty color set). Exposed for tests;
    /// mirrors the closure baked into the live power CDA.
    /// </summary>
    public static int CountColorlessCreatures(IEnumerable<ICard> controlled)
    {
        ArgumentNullException.ThrowIfNull(controlled);
        var count = 0;
        foreach (var c in controlled)
        {
            if (!c.HasType(CardType.Creature)) continue;
            if (CardColors.GetColors(c).Count == 0) count++;
        }
        return count;
    }

}
