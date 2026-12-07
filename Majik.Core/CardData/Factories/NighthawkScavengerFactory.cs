using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Nighthawk Scavenger (Zendikar Rising, {1}{B}{B}).
///
/// Creature — Vampire Rogue, printed P/T 1+*/3. Oracle text:
///   "Flying, deathtouch, lifelink
///    Nighthawk Scavenger's power is equal to 1 plus the number of card
///    types among cards in your opponents' graveyards."
///
/// ## Implementation
///
/// This card combines two existing engine patterns:
///
/// 1. <b>Keyword shell</b> — Flying (CR 702.9), Deathtouch (CR 702.2), and
///    Lifelink (CR 702.15) attached as <see cref="KeywordAbility"/> markers,
///    mirroring <see cref="VampireNighthawkFactory"/>. Combat reads these.
///
/// CR 604.3 — the characteristic-defining ability is the card's own
/// (<see cref="CharacteristicPowerToughness"/>), declared in <c>Create</c>: it
/// works in every zone, and on the battlefield applies in layer 7a
/// (CR 613.4a).
///
/// Printed P/T is 1/3 (CR 208.2c — the printed power is treated as the CDA's
/// value; we keep <c>BasePower=1, BaseToughness=3</c> as harmless seed
/// values that Layer 7a overwrites on every
/// <see cref="ContinuousEffectsService.Compute(Permanent)"/>).
/// </summary>
[CardName("Nighthawk Scavenger")]
public static class NighthawkScavengerFactory
{
    public const string CardName = "Nighthawk Scavenger";
    public const string Cost = "{1}{B}{B}";

    /// <summary>Build the card, with its characteristic-defining ability.</summary>
    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Printed P/T = 1/3 (the CDA overwrites power when active; toughness
        // is fixed at 3).
        var card = new Creature(
            CardName,
            Cost,
            power: 1,
            toughness: 3,
            subtypes: new[] { CardSubtype.Vampire, CardSubtype.Rogue });
        card.SetOwner(owner);
        card.SetController(owner);

        // CR 702.9 — Flying marker. Block restrictions enforced by combat.
        card.AddAbility(new KeywordAbility("Flying", card, owner));
        // CR 702.2 — Deathtouch marker. CombatAbilities.HasDeathtouch reads it.
        card.AddAbility(new KeywordAbility("Deathtouch", card, owner));
        // CR 702.15 — Lifelink marker. CombatAbilities.HasLifelink reads it.
        card.AddAbility(new KeywordAbility("Lifelink", card, owner));

        // CR 604.3 — characteristic-defining ability: the card's own, in every zone.
        card.DefinePowerToughness(new CharacteristicPowerToughness(
            Power: ctx => ComputePower(ctx.OpponentsGraveyards)));

        return card;
    }

    /// <summary>
    /// Compute the CDA power: <c>1 + (distinct <see cref="CardType"/> count
    /// across the supplied opponents'-graveyard cards)</c>. Pure helper
    /// exposed for tests; mirrors the closure baked into the live
    /// <see cref="CharacteristicPowerToughness"/>.
    /// </summary>
    public static int ComputePower(IEnumerable<ICard> opponentGraveyardCards)
    {
        ArgumentNullException.ThrowIfNull(opponentGraveyardCards);
        var types = new HashSet<CardType>();
        foreach (var card in opponentGraveyardCards)
        {
            foreach (var t in card.CardTypes)
            {
                types.Add(t);
            }
        }
        return 1 + types.Count;
    }

}
