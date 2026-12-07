using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Effects;
using Majik.Core.Events;
using Majik.Core.Players;
using Majik.Core.Zones;

namespace Majik.Core.CardData.Factories;

/// <summary>
/// Named-card factory for Tarmogoyf (Future Sight / Modern Masters reprints).
///
/// Creature — Lhurgoyf, {1}{G}
/// Oracle text: "Tarmogoyf's power is equal to the number of card types
/// among cards in all graveyards, and its toughness is equal to that
/// number plus 1."
///
/// ## Implementation
///
/// CR 604.3 — the characteristic-defining ability is the card's own
/// (<see cref="CharacteristicPowerToughness"/>), declared in <c>Create</c>: it
/// works in every zone, and on the battlefield applies in layer 7a
/// (CR 613.4a).
///
/// Printed P/T is 0/1 (CR 208.2c — when a CDA defines a value, the
/// printed value is treated as that value; we keep <c>BasePower=0,
/// BaseToughness=1</c> as harmless seed values, since Layer 7a will
/// overwrite them on every <see cref="ContinuousEffectsService.Compute(Permanent)"/>).
///
/// Cross-game graveyard access: the factory binds a
/// <see cref="Func{TResult}"/> closure over the supplied
/// <c>graveyardSource</c> (typically <c>() =&gt; players.SelectMany(p
/// =&gt; p.Zones.Graveyard.GetCards())</c>). The CDA is evaluated every
/// <see cref="ContinuousEffectsService.Compute(Permanent)"/>, so the
/// closure reads live graveyard state at lookup time — no caching, no
/// event subscriptions needed for the count itself.
/// </summary>
[CardName("Tarmogoyf")]
public static class TarmogoyfFactory
{
    public const string CardName = "Tarmogoyf";
    public const string Cost = "{1}{G}";

    /// <summary>Build the card, with its characteristic-defining ability.</summary>
    public static Creature Create(Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        // Printed P/T = 0/1 (the CDA will overwrite when active).
        var card = new Creature(
            CardName,
            Cost,
            power: 0,
            toughness: 1,
            subtypes: new[] { CardSubtype.Lhurgoyf });
        card.SetOwner(owner);
        card.SetController(owner);

        // CR 604.3 — characteristic-defining ability: the card's own, in every zone.
        card.DefinePowerToughness(new CharacteristicPowerToughness(
            Power: ctx => CountDistinctCardTypes(ctx.AllGraveyards),
            Toughness: ctx => CountDistinctCardTypes(ctx.AllGraveyards) + 1));

        return card;
    }

    /// <summary>
    /// Compute the distinct <see cref="CardType"/> count across the
    /// supplied graveyard cards. Pure helper exposed for tests; mirrors
    /// the closure baked into the live <see cref="CdaPowerToughnessEffect"/>.
    /// </summary>
    public static int CountDistinctCardTypes(IEnumerable<ICard> graveyardCards)
    {
        ArgumentNullException.ThrowIfNull(graveyardCards);
        var types = new HashSet<CardType>();
        foreach (var card in graveyardCards)
        {
            foreach (var t in card.CardTypes)
            {
                types.Add(t);
            }
        }
        return types.Count;
    }

}
