using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Primitives;
using Majik.Core.Services;
using Majik.Core.Effects;
using Majik.Core.Tokens;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Vaultborn Tyrant's power-4-or-greater enters trigger and its nontoken dies trigger.
/// The artifact token copies the object that died (Rules 603.4, 608.2h, 707.2).
/// </summary>
[CardName("Vaultborn Tyrant")]
public static class VaultbornTyrantFactory
{
    public const string CardName = "Vaultborn Tyrant";
    public const string Slug = "vaultborn-tyrant";
    public const string PrintedManaCost = "{5}{G}{G}";

    /// <summary>CR — "power 4 or greater" enters threshold.</summary>
    public const int PowerThreshold = 4;

    /// <summary>Life gained on the power-4+ ETB trigger.</summary>
    public const int LifeGain = 3;

    public static Creature Create(Player owner) => Create(owner, zones: null, triggers: null);

    public static Creature Create(Player owner, ZoneService? zones, TriggerManager? triggers)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Card shape (Creature — Dinosaur, {5}{G}{G}, 6/6, green, Trample
        // keyword marker) comes from the embedded JSON definition.
        var def = CardDefinitionLoader.FromEmbeddedResource(Slug);
        var card = (Creature)CardDefinitionFactory.Build(def, owner);
        Permanent abilitySource = card;

        // ----------------------------------------------------------------
        // ETB power-4+ trigger — CR 603.6a / 603.2.
        //   "Whenever this creature OR another creature you control with
        //    power 4 or greater enters, you gain 3 life and draw a card."
        // Fires on its OWN ETB too (it's a 6/6), so NO self-exclusion. The
        // power read is the entering creature's effective power at ETB
        // (CR 603.6d look-back state) via Creature.Power.
        // ----------------------------------------------------------------
        var etbCondition = new EventTriggerCondition<CardMovedEvent>((e, _) =>
        {
            if (e.ToZone != ZoneType.Battlefield) return false;
            if (!e.Card.HasType(CardType.Creature)) return false;
            if (!ReferenceEquals(e.Card.Controller, abilitySource.Controller ?? owner)) return false;
            if (e.Card is not Creature entering) return false;
            return entering.Power >= PowerThreshold;
        });

        var etbEffect = Effect.WithContext(
            $"{CardName}: gain {LifeGain} life and draw a card",
            ctx =>
            {
                var controller = ctx.You(abilitySource);
                // CR 119.3 — gain 3 life.
                Fx.GainLife(controller, LifeGain);
                // CR 121.1 — draw a card (routes through the replacement bus +
                // empty-library SBA flag, CR 120.3 / 704.5b).
                Fx.DrawCards(controller, 1);
            });

        var etbTrigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: etbCondition,
            effects: new IEffect[] { etbEffect },
            activeZones: new[] { ZoneType.Battlefield });

        card.AddAbility(etbTrigger);
        triggers?.RegisterTriggeredAbility(etbTrigger);

        // The token copies this ability too. Its intervening "if" prevents a token death from triggering it.
        var diesEffect = new Effect(
            $"{CardName}: create an artifact token copy of it",
            async rc => await TokenFactory.CreateCopiesAsync(abilitySource, rc.You(abilitySource), rc, zones: ResolvingGame.Zones(rc, zones),
                except: new CopyExceptions(AddTypes: [CardType.Artifact]), sourceObject: rc.SourceObject).ConfigureAwait(false));
        var diesTrigger = new TriggeredAbility(
            source: card, controller: owner, condition: Triggers.OnDies(card),
            effects: [diesEffect], interveningIfFor: static firing => firing.Source is Permanent { IsToken: false },
            activeZones: [ZoneType.Battlefield, ZoneType.Graveyard]);
        card.AddAbility(diesTrigger);
        triggers?.RegisterTriggeredAbility(diesTrigger);

        return card;
    }
}
