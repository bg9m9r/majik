using Majik.Core.Abilities;
using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Zones;
using DomainRule = Majik.Core.Rules.Domain;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Nishoba Brawler (Time Spiral, {1}{G}).
///
/// Creature — Cat Warrior, printed P/T <c>*/3</c>. Oracle text:
///   "Trample
///    Domain — Nishoba Brawler's power is equal to the number of basic
///    land types among lands you control."
///
/// ## Implementation
///
/// Card shape (type / subtypes / mana cost / toughness) is authored in
/// <c>nishoba-brawler.json</c> and materialized via
/// <see cref="CardDefinitionLoader.FromEmbeddedResource(string)"/> +
/// <see cref="CardDefinitionFactory.Build(CardDefinition, Player)"/>. The
/// two behavioural pieces — Trample and the Domain power CDA — are not
/// expressible in the data schema yet, so they are wired in C# on top of
/// the built card (same posture as <see cref="FangrenHunterFactory"/> for
/// Trample and <see cref="TarmogoyfFactory"/> for the CDA).
///
/// ### Trample (CR 702.19)
/// Attached as a <see cref="KeywordAbility"/> marker, read by
/// <see cref="Majik.Core.Combat.CombatAbilities.HasTrample"/> in the
/// combat damage-assignment path.
///
/// CR 604.3 — the characteristic-defining ability is the card's own
/// (<see cref="CharacteristicPowerToughness"/>), declared in <c>Create</c>: it
/// works in every zone, and on the battlefield applies in layer 7a
/// (CR 613.4a).
/// </summary>
[CardName("Nishoba Brawler")]
public static class NishobaBrawlerFactory
{
    public const string CardName = "Nishoba Brawler";
    public const string Slug = "nishoba-brawler";

    /// <summary>Build the card, with its characteristic-defining ability.</summary>
    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Card shape from the embedded JSON definition: Cat Warrior,
        // {1}{G}, printed toughness 3; the ability below defines the power.
        var definition = CardDefinitionLoader.FromEmbeddedResource(Slug);
        var card = (Creature)CardDefinitionFactory.Build(definition, owner);

        // CR 702.19 — Trample. CombatAbilities.HasTrample reads the marker.
        card.AddAbility(new KeywordAbility("Trample", card, owner));

        // CR 604.3 — characteristic-defining ability: the card's own, in every zone.
        card.DefinePowerToughness(new CharacteristicPowerToughness(Power: ctx => ctx.Domain));

        return card;
    }

}
