using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.CardData.MDFCs;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Counters;
using Majik.Core.Domain.DomainEvents;
using Majik.Core.Effects;
using Majik.Core.Players;
using Majik.Core.Services;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>Thing in the Ice and Awoken Horror, with a printed ability on each face.</summary>
[CardName("Thing in the Ice // Awoken Horror")]
public static class ThingInTheIceFactory
{
    public const string FrontName = "Thing in the Ice";
    public const string BackName = "Awoken Horror";
    public const string Slug = "thing-in-the-ice";
    public const int StartingIceCounters = 4;

    /// <summary>CR 122 — the ice-counter marker. Free-form opaque counter type
    /// (CR 122.1); consumed only by this card's cast trigger.</summary>
    public static readonly CounterType IceCounter = new("Ice");

    public static Creature Create(Player owner) => Create(owner, null);

    public static Creature Create(CardBuildContext context) =>
        Create(context.Owner, context.Services.Triggers, context.Services.Replacements);

    internal static Creature Create(Player owner, TriggerManager? triggers) =>
        Create(owner, triggers, owner.Game?.Services.Replacements);

    private static Creature Create(Player owner, TriggerManager? triggers, ReplacementBus? replacements)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Base shape from the embedded JSON definition (name, Creature, Horror
        // subtype, {1}{U}, 0/4). The JSON carries no abilities — Defender, the
        // ice counters, the MdfcState, and the cast trigger are layered below.
        var definition = CardDefinitionLoader.FromEmbeddedResource(Slug);
        var card = (Creature)CardDefinitionFactory.Build(definition, owner);

        // CR 702.3 — Defender keyword marker (same posture as Electrostatic
        // Field / Wall of Fire).
        card.AddFrontFaceAbility(new KeywordAbility("Defender", card, owner));

        // CR 711 — attach the transform-DFC face-tracker. Starts on the front
        // face (Thing in the Ice); Transform() flips IsBackFace. The back-face
        // characteristics carrier (Awoken Horror — 7/8 blue Kraken Horror)
        // drives the Layer-0 per-face replacement while back-face up.
        card.MdfcState = new MdfcState(FrontName, BackName,
            BackFaceCharacteristics.Creature(
                name: BackName,
                power: 7,
                toughness: 8,
                subtypes: new[] { CardSubtype.Kraken, CardSubtype.Horror },
                colors: new[] { Majik.Core.ValueObjects.ManaColor.Blue }));

        // CR 122.6 / 614.1c. The counters are part of each battlefield entry.
        if (replacements is not null)
            replacements.Register(new EntersWithCountersReplacement(card, IceCounter, StartingIceCounters));
        else
            CountersService.Add(card, IceCounter, StartingIceCounters);

        // CR 603.1 — "Whenever you cast an instant or sorcery spell, remove an
        // ice counter from this creature. Then if it has no ice counters on it,
        // transform it." Predicate: the spell's controller is "you" (this
        // card's controller) AND the spell's card is an Instant or Sorcery
        // (CR 205.3). Same on-cast predicate shape as Electrostatic Field.
        var condition = new EventTriggerCondition<SpellCastEvent>(static (e, ability) =>
        {
            var caster = e.Spell.Controller;
            if (caster is null || !ReferenceEquals(caster, ability.Controller))
                return false;

            var spellCard = e.Spell.Card;
            return spellCard.HasType(CardType.Instant)
                || spellCard.HasType(CardType.Sorcery);
        });

        var castEffect = Effect.WithContext(
            $"{FrontName}: remove an ice counter; transform if none remain",
            static rc =>
            {
                if (rc.Source is not { } abilitySource || !rc.SourceIsStillThatPermanent(abilitySource)) return;

                // CR 122.3 — remove one ice counter (CounterCollection.Remove
                // never goes below zero).
                CountersService.Remove(abilitySource, IceCounter);

                // CR 608.2c. The condition is checked after removing the counter.
                if (abilitySource.Counters.Count(IceCounter) == 0)
                {
                    Primitives.Transforming.Transform(rc, abilitySource);
                }
            });

        var trigger = new TriggeredAbility(
            source: card,
            controller: owner,
            condition: condition,
            effects: new IEffect[] { castEffect },
            activeZones: new[] { ZoneType.Battlefield });

        card.AddFrontFaceAbility(trigger);
        triggers?.RegisterTriggeredAbility(trigger);

        // CR 701.27e, 701.28a — the incoming face triggers from the
        // committed event only when its resulting characteristics match.
        var bounce = new TriggeredAbility(card, owner,
            Triggers.OnThisTransformsInto(static permanent => CardNames.Has(permanent, BackName)),
            effects: [new Effect($"{BackName}: return all non-Horror creatures", static async rc =>
            {
                var players = rc.Game?.AllPlayers ?? rc.Controller?.Game?.Players;
                if (players is null) return;
                var zones = ResolvingGame.Zones(rc, null);
                if (zones is null) return;

                var toBounce = ApnapOrdering.PlayersThisTurn(players)
                    .SelectMany(player => player.Zones.Battlefield.GetCards())
                    .OfType<Permanent>()
                    .Where(permanent => permanent.IsEffectivelyCreature() && !CurrentTypes.HasSubtype(permanent, CardSubtype.Horror))
                    .ToList();
                using (zones.Simultaneously())
                {
                    foreach (var permanent in toBounce)
                        await zones.MoveCardToAsync(permanent, ZoneType.Hand, rc).ConfigureAwait(false);
                }
            })], activeZones: [ZoneType.Battlefield]);
        card.AddBackFaceAbility(bounce);
        triggers?.RegisterTriggeredAbility(bounce);

        return card;
    }

}
