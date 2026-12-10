using Majik.Core.Cards;
using Majik.Core.Costs;
using Majik.Core.Payments;
using Majik.Core.ValueObjects;

namespace Majik.Core.Game.Casting;

/// <summary>
/// CR 601.2c / 601.2f — a spell whose total depends on what it targets
/// ("costs {2} less to cast if it targets a blue spell"). The dry run prices
/// the cheapest legal target, and a cast with priority of one target offers
/// only the targets whose total can be paid. With more than one target
/// ("up to two target nonland permanents") any of them may earn the reduction,
/// so none is withheld and a choice that cannot be paid is reversed
/// (CR 732.1). One request only.
/// </summary>
internal static class TargetPricedCost
{
    public static bool Applies(ICard card, SpellDefinition definition) =>
        definition.TargetRequests is [_]
        && card.Abilities.OfType<CostReductionAbility>().Any(a => a.ReadsTargets);

    /// <summary><paramref name="read"/> as if <paramref name="targets"/> had
    /// been chosen; the card is left as it was.</summary>
    public static T With<T>(Card card, IReadOnlyList<object> targets, Func<T> read)
    {
        var before = card.PendingCastTargets;
        card.SetPendingCastTargets([targets]);
        try
        {
            return read();
        }
        finally
        {
            if (before is null) card.ClearPendingCastTargets();
            else card.SetPendingCastTargets(before);
        }
    }

    /// <summary>The cheapest of <paramref name="total"/> over the legal
    /// targets; <paramref name="total"/> read with none chosen when there is
    /// no target to try. Never with the targets of an earlier cast.</summary>
    public static TotalCost Cheapest(ICard card, SpellDefinition definition, GameContext ctx, Func<TotalCost> total)
    {
        if (card is not Card concrete || !Applies(card, definition)) return total();
        var best = With(concrete, [], total);
        var chooser = new Targeting.TargetChooser(ctx.Self, card, SourceIsSpell: true);
        foreach (var target in Targeting.TargetEvaluator.Candidates(definition.TargetRequests[0].Spec, ctx, chooser))
        {
            var priced = With(concrete, [target], total);
            if (priced.Mana.CheapestTotal < best.Mana.CheapestTotal) best = priced;
        }
        return best;
    }
}
