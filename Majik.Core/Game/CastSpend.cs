using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Mana;
using Majik.Core.Players;

namespace Majik.Core.Game;

/// <summary>
/// CR 601.2g-h — the mana spend of one cast: the spell's own spend (CR 106.4)
/// with the objects its alternative cost takes kept out of the mana abilities
/// that would use them up (<see cref="ManaSpendContext.KeptForCost"/>). The
/// offer, the mana prompt, the refusal of a named source and the payment all
/// build the spend here, so they agree.
/// </summary>
public static class CastSpend
{
    /// <summary>The spend for casting <paramref name="card"/> for
    /// <paramref name="alternative"/> (null: its mana cost).</summary>
    public static ManaSpendContext For(ICard card, Player caster, IAlternativeCost? alternative) =>
        ManaSpendContext.ForProspectiveCast(card, caster)
            .KeepingForCost((alternative as PrintedAlternativeCost)?.Kept(card, caster));
}
