using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Aurelia, the Warleader (Gatecrash, {2}{R}{R}{W}{W}).
/// Legendary Creature — Angel 3/4. Oracle text (verified against Scryfall):
///   "Flying, vigilance, haste
///    Whenever Aurelia attacks for the first time each turn, untap all
///    creatures you control. After this phase, there is an additional combat
///    phase."
///
/// ## Implementation
///
/// The base shape (name, Legendary supertype, Creature, Angel subtype,
/// {2}{R}{R}{W}{W}, 3/4) is materialised from the embedded JSON definition
/// (<c>aurelia-the-warleader.json</c>) via
/// <see cref="CardDefinitionLoader.FromEmbeddedResource"/> +
/// <see cref="CardDefinitionFactory.Build"/>. The three keyword markers and the
/// first-attack-each-turn trigger are layered on here (the JSON
/// <c>AbilityDefinition</c> schema doesn't express attack triggers — same
/// posture as <see cref="LyraDawnbringerFactory"/> /
/// <see cref="AdelineResplendentCatharFactory"/>).
///
/// - <b>Flying (CR 702.9)</b>, <b>Vigilance (CR 702.21)</b>,
///   <b>Haste (CR 702.10)</b> — <see cref="KeywordAbility"/> markers so
///   <c>ICard.Abilities</c> reflects the printed line and the combat / evasion
///   / summoning-sickness pipelines read them off the keyword set.
///
/// - <b>"Whenever Aurelia attacks for the FIRST TIME each turn" (CR 603.2 /
///   508.1f)</b> — a <see cref="CreatureAttacksEvent"/> trigger for this card,
///   matched once each turn: the flag is cleared as each turn starts and when
///   Aurelia changes zones (CR 400.7), so the additional combat she grants does
///   not trigger her again.
///
/// On resolution:
///   1. <b>"untap ALL creatures you control" (CR 701.20a)</b> — every
///      <see cref="Creature"/> the controller controls, INCLUDING Aurelia
///      herself (the printed text says "all", not "all other" — contrast
///      <see cref="CombatCelebrantFactory"/> which untaps only OTHER creatures).
///      Aurelia has vigilance so she is untapped already, but untapping her is a
///      no-op and the loop is uniform.
///   2. <b>"After this phase, there is an additional combat phase" (CR 506.4)</b>
///      — enqueue a combat-ONLY grant (<c>followedByMainPhase: false</c>) on the
///      per-game <see cref="AdditionalCombatRegistryProvider"/> queue
///      <see cref="TurnDriver"/> drains after the current combat. No additional
///      main phase follows.
///
/// ## Entry points
/// - <see cref="Create(CardBuildContext)"/> — what a game builds: everything.
/// - <see cref="Create(Player)"/> — the same abilities with no game to start
///   new turns, so the trigger matches once.
/// </summary>
[CardName("Aurelia, the Warleader")]
public static class AureliaTheWarleaderFactory
{
    public const string CardName = "Aurelia, the Warleader";
    public const string Slug = "aurelia-the-warleader";

    /// <summary>Granted keywords — CR 702.9 / 702.21 / 702.10.</summary>
    public const string Flying = "Flying";
    public const string Vigilance = "Vigilance";
    public const string Haste = "Haste";

    /// <summary>Aurelia as a game builds it.</summary>
    public static Creature Create(CardBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return Build(ctx.Owner, ctx.FlagForThisTurn);
    }

    /// <summary>The printed card with no game to start new turns.</summary>
    public static Creature Create(Player owner) => Build(owner, static _ => new TurnFlag());

    private static Creature Build(Player owner, Func<Creature, TurnFlag> flagFor)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Base shape from the embedded JSON definition (name, Legendary,
        // Creature, Angel, {2}{R}{R}{W}{W}, 3/4). No abilities in the JSON —
        // keywords + the attack trigger are layered on below.
        var definition = CardDefinitionLoader.FromEmbeddedResource(Slug);
        var card = (Creature)CardDefinitionFactory.Build(definition, owner);
        Permanent abilitySource = card;

        // CR 702.9 / 702.21 / 702.10 — Flying, vigilance, haste keyword markers.
        card.AddAbility(new KeywordAbility(Flying, card, owner));
        card.AddAbility(new KeywordAbility(Vigilance, card, owner));
        card.AddAbility(new KeywordAbility(Haste, card, owner));

        // CR 603.2 — "attacks for the first time each turn".
        var attacked = flagFor(card);
        var condition = new EventTriggerCondition<CreatureAttacksEvent>((e, _) =>
        {
            if (!ReferenceEquals(e.Attacker, abilitySource) || attacked.IsSet) return false;
            attacked.Set();
            return true;
        });

        var effect = Effect.WithContext(
            $"{CardName}: on first attack each turn, untap all creatures you control + an additional combat phase",
            rc =>
            {
                // "untap ALL creatures you control" (CR 701.20a) — including
                // Aurelia herself (printed "all", not "all other"). Untapping an
                // already-untapped creature is a no-op.
                using (Majik.Core.Primitives.Fx.ChangeTogether(rc))
                {
                    foreach (var c in rc.You(abilitySource).Zones.Battlefield.GetCards()
                                 .Creatures().ToList())
                    {
                        Majik.Core.Primitives.Fx.Untap(c);
                    }
                }

                // "After this phase, there is an additional combat phase."
                // CR 506.4 — enqueue a combat-ONLY grant (no following main
                // phase) on the per-game queue TurnDriver drains.
                AdditionalCombatRegistryProvider.Current.EnqueueAdditional(
                    followedByMainPhase: false);
            });

        card.AddAbility(new TriggeredAbility(
            source: card,
            controller: owner,
            condition: condition,
            effects: new IEffect[] { effect },
            // CR 113.6 — the trigger functions only from the battlefield.
            activeZones: new[] { ZoneType.Battlefield }));

        return card;
    }
}
