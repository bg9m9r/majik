using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Costs;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Mortivore (Odyssey, {3}{B}{B}).
///
/// Creature — Lhurgoyf. Oracle text:
///   "Mortivore's power and toughness are each equal to the number of
///    creature cards in all graveyards.
///    {B}: Regenerate Mortivore."
///
/// ## Implementation
///
/// CR 604.3 — the characteristic-defining ability is the card's own
/// (<see cref="CharacteristicPowerToughness"/>), declared in <c>Create</c>: it
/// works in every zone, and on the battlefield applies in layer 7a
/// (CR 613.4a).
///
/// Printed P/T is */* (CR 208.2c — when a CDA defines a value the printed
/// value is treated as that value); we seed <c>BasePower=0,
/// BaseToughness=0</c> as harmless placeholders since Layer 7a will
/// overwrite them on every
/// <see cref="ContinuousEffectsService.Compute(Permanent)"/>.
///
/// ## {B}: Regenerate Mortivore (CR 701.18 / 701.15a)
///
/// Wired as an <see cref="ActivatedAbility"/> whose sole cost is
/// <see cref="ManaCostCost"/> <c>{B}</c>. Resolution calls
/// <see cref="Permanent.AddRegenerationShield"/> on Mortivore — the next
/// time Mortivore would be destroyed this turn the shield consumes the
/// destroy, taps Mortivore, and clears damage (CR 701.15c). Shields
/// stack across multiple activations and clear during cleanup (CR 514.2).
/// </summary>
[CardName("Mortivore")]
public static class MortivoreFactory
{
    public const string CardName = "Mortivore";
    public const string Cost = "{2}{B}{B}";

    /// <summary>Build the card, with its characteristic-defining ability.</summary>
    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Printed P/T = */* (CDA-defined); seed 0/0 placeholders since
        // Layer 7a will overwrite them on every Compute.
        var card = new Creature(
            CardName,
            Cost,
            power: 0,
            toughness: 0,
            subtypes: new[] { CardSubtype.Lhurgoyf });
        Permanent abilitySource = card;
        card.SetOwner(owner);
        card.SetController(owner);

        // ---------------------------------------------------------------
        // {B}: Regenerate Mortivore.
        // CR 701.18 — "Regenerate [self]" = create a regeneration shield
        // on the target (CR 701.15a). Activated ability, regular speed,
        // any number of times per turn (shields stack and clear at EOT).
        //
        // RE-SOURCE-SAFE (agatha-bespoke-factory-resolutioncontext-source-
        // migration): the effect shields the live ResolutionContext.Source
        // (the ability's own Source at resolution) rather than capturing
        // `card`, falling back to `card` only on the context-less legacy sync
        // path. Marked RebindSafe so Agatha's Soul Cauldron re-homes the REAL
        // regenerate ability to a counter-bearing bearer via
        // ActivatedAbility.RebindTo (CR 707.2 / 613.1f). (Mortivore's CDA P/T
        // is a static, not an activated ability, so it is unaffected — Agatha
        // grants only activated abilities.)
        // ---------------------------------------------------------------
        var regenerateEffect = new Effect(
            $"{CardName}: regenerate self (CR 701.18)",
            ctx =>
            {
                var subject = (ctx.Source as Permanent) ?? abilitySource;
                subject.AddRegenerationShield();
                return ValueTask.CompletedTask;
            });

        card.AddAbility(new ActivatedAbility(
            source: card,
            controller: owner,
            costs: new ICost[] { new ManaCostCost("{B}") },
            effects: new IEffect[] { regenerateEffect },
            rebindSafe: true));

        // CR 604.3 — characteristic-defining ability: the card's own, in every zone.
        card.DefinePowerToughness(CharacteristicPowerToughness.Each(
            ctx => CountCreatureCards(ctx.AllGraveyards)));

        return card;
    }

    /// <summary>
    /// Count creature cards (<see cref="CardType.Creature"/>) across the
    /// supplied graveyard cards. Pure helper exposed for tests; mirrors
    /// the closure baked into the live
    /// <see cref="CharacteristicPowerToughness"/>.
    /// </summary>
    public static int CountCreatureCards(IEnumerable<ICard> graveyardCards)
    {
        ArgumentNullException.ThrowIfNull(graveyardCards);
        var count = 0;
        foreach (var card in graveyardCards)
        {
            if (card.HasType(CardType.Creature)) count++;
        }
        return count;
    }

}
