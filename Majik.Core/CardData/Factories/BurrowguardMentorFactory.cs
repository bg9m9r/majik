using Majik.Core.CardData.Definitions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Burrowguard Mentor (Bloomburrow, {G}{W}).
///
/// Creature — Rabbit Soldier, printed power "*" / toughness "*". Oracle text
/// (verified against Scryfall 2026-06-23):
///   "Trample
///    Burrowguard Mentor's power and toughness are each equal to the number of
///    creatures you control."
///
/// ## Shape source
/// Card identity (name, {G}{W}, Creature — Rabbit Soldier, green + white, and
/// the Trample keyword marker) is materialised from the embedded JSON
/// definition (<c>burrowguard-mentor.json</c>) via
/// <see cref="CardDefinitionLoader.FromEmbeddedResource"/> +
/// <see cref="CardDefinitionFactory.Build"/> — same data-driven posture as
/// <see cref="ConiferWurmFactory"/> (Trample-from-JSON) and
/// <see cref="AdelineResplendentCatharFactory"/> (creatures-you-control CDA).
/// The JSON <c>keywords</c> line becomes a plain <see cref="KeywordAbility"/>
/// marker automatically (CardDefRuntime keyword path). The characteristic-
/// defining P/T is layered on here — the JSON <c>AbilityDefinition</c> schema
/// does not express CDA P/T.
///
/// ## Implemented (v1)
/// - <b>Trample (CR 702.19)</b> — a <see cref="KeywordAbility"/> marker emitted
///   from the JSON keyword line; CombatDamage reads it for excess-damage
///   trampling.
/// CR 604.3 — the characteristic-defining ability is the card's own
/// (<see cref="CharacteristicPowerToughness"/>), declared in <c>Create</c>: it
/// works in every zone, and on the battlefield applies in layer 7a
/// (CR 613.4a).
/// </summary>
[CardName("Burrowguard Mentor")]
public static class BurrowguardMentorFactory
{
    public const string CardName = "Burrowguard Mentor";
    public const string Slug = "burrowguard-mentor";

    private static readonly CardDefinition Definition =
        CardDefinitionLoader.FromEmbeddedResource(Slug);

    /// <summary>Build the card, with its characteristic-defining ability.</summary>
    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Base shape from the embedded JSON definition: Creature — Rabbit Soldier,
        // {G}{W}, green + white, Trample keyword marker; printed P/T seeded 0/0
        // (CR 208.2c — "*" treated as the CDA-defined value, Layer 7a overwrites).
        var card = (Creature)CardDefinitionFactory.Build(Definition, owner);
        card.SetOwner(owner);
        card.SetController(owner);

        // CR 604.3 — characteristic-defining ability: the card's own, in every zone.
        card.DefinePowerToughness(CharacteristicPowerToughness.Each(
            ctx => ctx.PermanentsYouControl(CardType.Creature).Count()));

        return card;
    }

    /// <summary>
    /// Count "creatures you control" among the supplied cards. Pure helper
    /// exposed for tests; mirrors the closure baked into the live CDA.
    /// </summary>
    public static int CountCreatures(IEnumerable<ICard> cards)
    {
        ArgumentNullException.ThrowIfNull(cards);
        return cards.Count(c => c.HasType(CardType.Creature));
    }

}
