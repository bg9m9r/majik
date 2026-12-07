using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Keywords;
using Majik.Core.Players;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Heart of Kiran (Aether Revolt, {2}).
///
/// Legendary Artifact — Vehicle 4/4. Oracle text:
///   "Flying, vigilance"
///   "Crew 3 (Tap any number of creatures you control with total power 3
///    or greater: This Vehicle becomes an artifact creature until end of
///    turn.)"
///   "You may remove a loyalty counter from a planeswalker you control
///    rather than pay the crew cost for Heart of Kiran." (i.e. alt-crew
///    cost: remove 1 loyalty counter from a PW you control instead of
///    tapping creatures with total power ≥ 3.)
///
/// ## Implementation
///
/// - Shell follows the Vehicle MVP convention (mirrors
///   <see cref="EsikasChariotFactory"/> / <see cref="SmugglersCopterFactory"/>):
///   a <see cref="Creature"/> with <see cref="CardType.Artifact"/>
///   additively stamped (CR 301.1 / 302.1). Base P/T 4/4. Legendary supertype
///   + Vehicle subtype.
/// - <b>Flying</b> (CR 702.9) and <b>Vigilance</b> (CR 702.20): both
///   surfaced as <see cref="KeywordAbility"/> markers; combat code
///   consumes them via <see cref="Majik.Core.Combat.CombatAbilities"/>.
/// - <b>Crew 3</b> (CR 702.122) and the loyalty cost paid instead are two
///   activated abilities (<see cref="CrewAndSaddle"/>); activating the second
///   is the "you may".
/// </summary>
[CardName("Heart of Kiran")]
public static class HeartOfKiranFactory
{
    public const string CardName = "Heart of Kiran";
    public const string PrintedManaCost = "{2}";
    public const int CrewCost = 3;
    public const int VehiclePower = 4;
    public const int VehicleToughness = 4;

    /// <summary>Construct Heart of Kiran.</summary>
    public static Artifact Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // CR 301.7 — a Vehicle is an artifact, not a creature. Its printed power
        // and toughness apply while something makes it one (crew, CR 702.122a).
        var card = new Artifact(
            name: CardName,
            manaCost: PrintedManaCost,
            supertypes: new[] { CardSupertype.Legendary },
            subtypes: new[] { CardSubtype.Vehicle });
        card.SetPrintedPowerToughness(VehiclePower, VehicleToughness);

        card.SetOwner(owner);
        card.SetController(owner);

        // CR 702.9 / 702.20 — Flying + Vigilance markers.
        card.AddAbility(new KeywordAbility("Flying", card, owner));
        card.AddAbility(new KeywordAbility("Vigilance", card, owner));

        // CR 702.122a — the printed crew cost, then the one that may be paid
        // instead of it.
        card.AddAbility(CrewAndSaddle.Crew(card, owner, CrewCost));
        card.AddAbility(CrewAndSaddle.CrewFor(
            card, owner, new RemoveLoyaltyCounterCost(), "Crew by removing a loyalty counter"));

        return card;
    }
}
