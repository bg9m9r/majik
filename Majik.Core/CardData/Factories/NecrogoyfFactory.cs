using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.StateMachine;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Necrogoyf (Modern Horizons 2, {3}{B}{B}).
///
/// Creature — Lhurgoyf */4. Oracle text (verified against Scryfall 2026-06-14):
///   "Necrogoyf's power is equal to the number of creature cards in all
///    graveyards.
///    At the beginning of each player's upkeep, that player discards a card.
///    Madness {1}{B}{B}"
///
/// ## Shape source
/// Card identity (name, {3}{B}{B}, 0/4 placeholder, Creature — Lhurgoyf) is
/// loaded from <c>Majik.Core/CardData/Cards/necrogoyf.json</c> via
/// <see cref="CardDefinitionLoader.FromEmbeddedResource"/> and built through
/// <see cref="CardDefinitionFactory"/>. The CDA power + upkeep discard trigger
/// are attached in code below.
///
/// ## Implemented (v1)
///
/// - <b>*/4 Creature — Lhurgoyf at {3}{B}{B}.</b> Toughness is a FIXED printed
///   4; only the power is characteristic-defined.
///
/// CR 604.3 — the characteristic-defining ability is the card's own
/// (<see cref="CharacteristicPowerToughness"/>), declared in <c>Create</c>: it
/// works in every zone, and on the battlefield applies in layer 7a
/// (CR 613.4a).
///
/// - <b>"At the beginning of each player's upkeep, that player discards a
///   card" (CR 603.1 / CR 500.4).</b> Symmetric upkeep trigger (fires on EVERY
///   player's upkeep, like Sulfuric Vortex / Asylum Visitor). The active
///   upkeep player is captured off <see cref="StepStartedEvent.Player"/>; on
///   resolution THAT player discards a card via <see cref="Fx.Discard"/> (the
///   central discard funnel — v1 deterministic first-card pick, agent choice
///   deferred, same posture as Liliana of the Veil).
///
/// ## Madness (NOT wired here — intrinsic)
/// Madness {1}{B}{B} works intrinsically for every catalogued card (CR 702.35)
/// via <see cref="Majik.Core.Keywords.MadnessCatalog"/> consulted by the
/// central discard funnel <see cref="Fx.DiscardCard"/>; "Necrogoyf" is
/// catalogued at {1}{B}{B}, so the madness line needs no factory code.
/// </summary>
[CardName("Necrogoyf")]
public static class NecrogoyfFactory
{
    public const string CardName = "Necrogoyf";

    private static readonly CardDefinition Definition =
        CardDefinitionLoader.FromEmbeddedResource("necrogoyf");

    /// <summary>Fixed printed toughness (CR 208.2c — only power is CDA).</summary>
    public const int FixedToughness = 4;

    /// <summary>Build the card, with its characteristic-defining ability.</summary>
    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = (Creature)CardDefinitionFactory.Build(Definition, owner);
        card.SetOwner(owner);
        card.SetController(owner);

        // ----------------------------------------------------------------
        // "At the beginning of each player's upkeep, that player discards a
        //  card." — CR 603.1 / CR 500.4.
        // Symmetric — fires on EVERY player's upkeep (StepStartedEvent.Player
        // captures the active upkeep player). On resolution THAT player
        // discards a card through the central discard funnel.
        // ----------------------------------------------------------------
        Player? upkeepPlayer = null;

        var upkeepCondition = new EventTriggerCondition<StepStartedEvent>((e, _) =>
        {
            if (e.StepType != StepStateType.Upkeep) return false;
            upkeepPlayer = e.Player;
            return true;
        });

        var upkeepEffect = new Effect(
            $"{CardName}: that player discards a card (each player's upkeep)",
            () =>
            {
                // CR 113.7a, 603.6a — the ability resolves even if its source has left the battlefield.
                var target = upkeepPlayer;
                upkeepPlayer = null;
                if (target == null) return;
                // CR 701.16 — "that player discards a card." Routes through
                // Fx.Discard (the central funnel) so the discard publishes a
                // DiscardedEvent and any madness/discard triggers observe it.
                Fx.Discard(target, 1);
            });

        var upkeepTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: upkeepCondition,
            effects: new IEffect[] { upkeepEffect },
            activeZones: new[] { ZoneType.Battlefield });

        card.AddAbility(upkeepTrigger);

        // CR 604.3 — characteristic-defining ability: the card's own, in every zone.
        card.DefinePowerToughness(new CharacteristicPowerToughness(
            Power: ctx => MortivoreFactory.CountCreatureCards(ctx.AllGraveyards)));

        return card;
    }

}
