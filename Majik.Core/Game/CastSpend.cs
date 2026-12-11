using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Mana;
using Majik.Core.Payments;
using Majik.Core.Players;

namespace Majik.Core.Game;

/// <summary>
/// CR 601.2g-h — the mana spend of one cast: the spell's own spend (CR 106.4)
/// with everything its other costs use withheld from the mana abilities that
/// would use it too (<see cref="ManaSpendContext.Withholds"/>): the objects a
/// printed alternative cost takes, and the permanents delve, improvise and
/// convoke payments tap. The one place a cast's spend is built: the offer, the
/// mana prompt, the refusal of a named source and the payment all read it, so
/// they agree.
/// </summary>
public static class CastSpend
{
    /// <summary>The spend for casting <paramref name="card"/> for
    /// <paramref name="alternative"/> (null: its mana cost), with
    /// <paramref name="costs"/> paying part of the total (null: none chosen).</summary>
    public static ManaSpendContext For(
        ICard card, Player caster, IAlternativeCost? alternative, IEnumerable<IAdditionalCost>? costs = null, int? chosenX = null)
    {
        var parts = costs?.Cast<object>() ?? [];
        if (alternative is SacrificeRatherThanPayAlternativeCost sacrifice)
        {
            sacrifice.Bind(caster, card);
            parts = parts.Prepend(sacrifice);
        }
        else if (alternative is IChooseCardsCost cards) parts = parts.Prepend(cards);
        var spend = ManaSpendContext.ForSpell(new ProspectiveSpell(card, caster) { ChosenX = chosenX })
            .Taking((alternative as PrintedAlternativeCost)?.Kept(card, caster))
            .Withholding(TotalCostPayments.TappedFor(costs))
            .Taking(costs?.OfType<DelveCost>().SelectMany(part => part.PaidWith).ToArray())
            .Reserving(parts, caster, (alternative as PrintedAlternativeCost)?.Spec.Life ?? 0);
        IReadOnlyList<ICard>? picked = alternative switch
        {
            SacrificeRatherThanPayAlternativeCost { Chosen: { } permanents } => permanents,
            IChooseCardsCost { ChosenCards: { } chosen } => chosen,
            _ => null,
        };
        return picked is null ? spend : spend with
        {
            ObjectNominations = new Dictionary<object, ObjectPayment.Nomination>(ReferenceEqualityComparer.Instance)
            { [alternative!] = new(picked, Complete: true) },
        };
    }
}
