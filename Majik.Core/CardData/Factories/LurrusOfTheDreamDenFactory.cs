using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Players;
using Majik.Core.Rules;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Lurrus of the Dream-Den (Ikoria, {W}{B}).
///
/// Legendary Creature — Cat Nightmare 3/2. Oracle text:
///   "Lifelink
///    Companion — Each permanent card in your starting deck has mana
///    value 2 or less.
///    During each of your turns, you may cast one permanent spell with
///    mana value 2 or less from your graveyard."
///
/// ## Implemented (v1)
/// - 3/2 Legendary Creature — Cat Nightmare with Lifelink keyword.
/// - Static ability surfaced on the card (<see cref="StaticAbility"/>)
///   with a description containing "cast one permanent spell with mana
///   value 2 or less from your graveyard".
/// - The graveyard permission (CR 601.3): registered with
///   <see cref="ZonePlayPermissions.WhileOnBattlefield"/> as casts of permanent
///   cards with mana value 2 or less from its controller's graveyard, during
///   their turn, once each turn. The priority offer lists them
///   (<see cref="PlayPermissions.Casts"/>); the cast pays the card's own cost.
/// ## Companion (deck-construction half)
/// The companion deck-construction rule (CR 702.139 — "Each permanent
/// card in your starting deck has mana value 2 or less") is exposed via
/// <see cref="CompanionRestriction"/>, an
/// <see cref="ICompanionRestriction"/> that
/// <see cref="Majik.Core.Rules.CompanionValidator"/> consumes at
/// deck-registration time. The runtime "cast from outside the game"
/// pipeline is still deferred — the engine has no sideboard zone yet
/// (see <see cref="Majik.Core.Zones.ZoneType"/>), so the once-per-game
/// companion-tax cast is layered on once that surface lands. Until
/// then, the runtime grant ("during each of your turns, you may cast
/// one permanent spell with mana value 2 or less from your graveyard")
/// is the only in-game effect wired.
/// </summary>
[CardName("Lurrus of the Dream-Den")]
public static class LurrusOfTheDreamDenFactory
{
    /// <summary>
    /// Mana-value ceiling for "permanent spell with mana value 2 or less"
    /// — surfaced as a constant so tests and callers don't repeat the
    /// magic number.
    /// </summary>
    public const int MaxGraveyardCastManaValue = 2;

    /// <summary>
    /// CR 702.139 — Lurrus's companion deck-construction predicate:
    /// "Each permanent card in your starting deck has mana value 2 or
    /// less." Surfaced as a static singleton so deck-registration call
    /// sites can validate without instantiating Lurrus.
    /// </summary>
    public static ICompanionRestriction CompanionRestriction { get; } =
        new LurrusCompanionRestriction();

    /// <summary>Build Lurrus of the Dream-Den.</summary>
    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var card = new Creature(
            name: "Lurrus of the Dream-Den",
            manaCost: "{W}{B}",
            power: 3,
            toughness: 2,
            supertypes: new[] { CardSupertype.Legendary },
            subtypes: new[] { CardSubtype.Cat, CardSubtype.Nightmare });
        Permanent abilitySource = card;

        card.SetOwner(owner);
        card.SetController(owner);

        // CR 702.15 — Lifelink. Damage dealt by this creature also causes
        // its controller to gain that much life.
        card.AddAbility(new KeywordAbility("Lifelink", card, owner));

        card.AddAbility(new StaticAbility(
            source: card,
            controller: owner,
            description:
                "During each of your turns, you may cast one permanent spell "
                + "with mana value 2 or less from your graveyard.",
            isActiveCheck: () => abilitySource.Zone == ZoneType.Battlefield));

        // CR 601.3 — the permission itself, held while Lurrus is on the
        // battlefield. Each Lurrus object has its own once-a-turn use (CR
        // 400.7).
        ZonePlayPermissions.WhileOnBattlefield(card, new ZonePlayPermission
        {
            From = ZoneType.Graveyard,
            Spells = static c => IsPermanentSpell(c)
                && SpellManaValue.Of(c) <= MaxGraveyardCastManaValue,
            DuringYourTurnOnly = true,
            OnceEachTurn = true,
        });

        return card;
    }

    /// <summary>
    /// CR 110.4 — a card with a permanent type, which instants and sorceries
    /// are not.
    /// </summary>
    public static bool IsPermanentSpell(ICard card)
    {
        if (card == null) return false;
        if (card.HasType(CardType.Instant)) return false;
        if (card.HasType(CardType.Sorcery)) return false;
        return card.HasType(CardType.Artifact)
            || card.HasType(CardType.Creature)
            || card.HasType(CardType.Enchantment)
            || card.HasType(CardType.Land)
            || card.HasType(CardType.Planeswalker);
    }

    /// <summary>
    /// Read the mana-cost value object from an <see cref="ICard"/>. Falls
    /// back to <see cref="ManaCost.Parse"/> when the concrete subclass
    /// isn't <see cref="Card"/> (third-party / future ICard implementors).
    /// </summary>
    internal static ManaCost ManaCostOf(ICard card)
    {
        if (card is Card concrete) return concrete.ManaCostValue;
        return ManaCost.Parse(card.ManaCost);
    }
}

/// <summary>
/// CR 702.139 — Lurrus's deck-construction predicate: "Each permanent
/// card in your starting deck has mana value 2 or less." Non-permanent
/// cards (instants, sorceries) are unconstrained per the printed wording
/// ("each permanent card"); among permanents (artifact, creature,
/// enchantment, land, planeswalker, battle), every one must satisfy
/// <see cref="ValueObjects.ManaCost.TotalValue"/> ≤
/// <see cref="LurrusOfTheDreamDenFactory.MaxGraveyardCastManaValue"/>.
/// </summary>
internal sealed class LurrusCompanionRestriction : ICompanionRestriction
{
    public string Description =>
        "Each permanent card in your starting deck has mana value 2 or less.";

    public bool IsSatisfiedBy(IEnumerable<ICard> startingDeck)
    {
        ArgumentNullException.ThrowIfNull(startingDeck);
        foreach (var card in startingDeck)
        {
            if (card == null) continue;
            if (!LurrusOfTheDreamDenFactory.IsPermanentSpell(card)) continue;
            var mv = LurrusOfTheDreamDenFactory.ManaCostOf(card).TotalValue;
            if (mv > LurrusOfTheDreamDenFactory.MaxGraveyardCastManaValue)
                return false;
        }
        return true;
    }
}
