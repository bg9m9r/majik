using System.Text.RegularExpressions;
using Majik.Core.Abilities;
using Majik.Core.Costs;
using Majik.Core.Game;

namespace Majik.Core.Players.Agents;

/// <summary>
/// #3925 — a bot's policy, not a rule. CR 119.4 lets a player pay life equal
/// to their life total (<see cref="Rules.LifePayment.CanPay"/> answers that for
/// every seat alike); the player then loses the game (CR 704.5a). A bot does
/// not choose such a payment: the agents filter the engine's offers through
/// <see cref="Refuses"/> where they choose an optional action, and decline a
/// "pay N life" offer through <see cref="RefusesOffer"/>. A payment the bot
/// is made to make (a mandatory cost) never passes through here.
/// </summary>
public static class BotLifePolicy
{
    private static readonly Regex PayLife = new(@"pay (\d+) life", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>The life an offered priority action pays as part of its costs.</summary>
    public static int LifePaidBy(PriorityAction action) => action switch
    {
        PriorityAction.ActivateAbility a => a.Ability.Costs.Sum(LifeOf),
        PriorityAction.CastSpell c => AlternativeLife(c) + (c.AdditionalCosts?.Sum(x => x is ICost cost ? LifeOf(cost) : 0) ?? 0),
        _ => 0,
    };

    /// <summary>True when the bot declines <paramref name="action"/>: its life
    /// payment would take <paramref name="self"/> to 0 or less. The life
    /// counts the Phyrexian pips the payment would pay with life
    /// (<see cref="PhyrexianLifeNeeded"/>, #3885), so a cast the payment
    /// would refuse is never chosen.</summary>
    public static bool Refuses(PriorityAction action, Player self, IEnumerable<Player>? allPlayers = null) =>
        Rules.LifePayment.IsLethal(self, LifePaidBy(action) + action switch
        {
            PriorityAction.CastSpell c => PhyrexianLifeNeeded(c, self, allPlayers),
            PriorityAction.ActivateAbility a => PhyrexianLifeNeeded(a, self),
            _ => 0,
        });

    /// <summary><see cref="PhyrexianLifeNeeded(PriorityAction.CastSpell, Player, IEnumerable{Player}?)"/>
    /// for an activation cost (CR 107.4f, 602.2b).</summary>
    public static int PhyrexianLifeNeeded(PriorityAction.ActivateAbility activation, Player self)
    {
        ArgumentNullException.ThrowIfNull(activation);
        ArgumentNullException.ThrowIfNull(self);
        var costs = activation.Ability.Costs;
        if (!costs.Any(c => c is ManaCostCost mana && mana.Cost.PhyrexianPips.Count > 0)) return 0;
        var source = activation.Ability.Source as Cards.ICard;
        var spend = Mana.ManaSpendContext.ForAbilityCost(source);
        var total = Payments.TotalCost.Of(costs, self, spend).Mana;
        return LifeForPips(total, spend, self, Payments.TotalCost.SourceSpentBy(costs, source));
    }

    /// <summary>
    /// CR 107.4f, 601.2f-h — the least life the payment of <paramref name="cast"/>'s
    /// total cost pays for its Phyrexian pips: the fewest pips paid with 2 life
    /// each such that the floating mana or the bot's sources pay the rest (the
    /// split auto-pay makes, lethal splits counted). 0 for a cost with no
    /// Phyrexian pip, or when no split can be paid (the offer is then not
    /// made).
    /// </summary>
    public static int PhyrexianLifeNeeded(PriorityAction.CastSpell cast, Player self, IEnumerable<Player>? allPlayers)
    {
        ArgumentNullException.ThrowIfNull(cast);
        ArgumentNullException.ThrowIfNull(self);
        ValueObjects.ManaCost total;
        try
        {
            total = CostReduction.TotalCost(cast.Card, self, allPlayers, cast.AlternativeCost, cast.AdditionalCosts);
        }
        catch (InvalidOperationException)
        {
            return 0;
        }
        if (total.PhyrexianPips.Count == 0) return 0;
        return LifeForPips(total, Mana.ManaSpendContext.ForProspectiveCast(cast.Card, self), self, cast.Card);
    }

    private static int LifeForPips(ValueObjects.ManaCost total, Mana.ManaSpendContext spend, Player self, Cards.ICard? exclude)
    {
        var pool = self.SpendablePool(spend);
        var resolver = new Payments.PaymentContext(self, Effects.ContinuousEffectsServiceProvider.Get(self)).Search;
        foreach (var split in total.PhyrexianSplits().OrderBy(x => x.Count))
        {
            var rest = total.PayPhyrexian(split);
            if (pool.CanPay(rest) || resolver.TryAutoSelectSources(self, rest, out _, exclude, spend))
                return 2 * split.Count;
        }
        return 0;
    }

    /// <summary>True when the bot declines a yes/no offer to "pay N life" that
    /// would take <paramref name="self"/> to 0 or less (a shock land).</summary>
    public static bool RefusesOffer(Player self, string? question) =>
        PayLife.Match(question ?? string.Empty) is { Success: true } m
        && Rules.LifePayment.IsLethal(self, int.Parse(m.Groups[1].Value));

    private static int LifeOf(ICost cost) => cost switch
    {
        AdditionalCost a => a.LifeAmount,
        PayLifeCost p => p.Amount,
        _ => 0,
    };

    private static int AlternativeLife(PriorityAction.CastSpell c) => c.AlternativeCost switch
    {
        PhyrexianManaAlternativeCost p => p.LifeCost,
        PayLifeIfControlSwampAlternativeCost s => s.LifeAmount,
        PrintedAlternativeCost printed => printed.Spec.Life,
        PayLifeEqualToManaValueAlternativeCost => PayLifeEqualToManaValueAlternativeCost.LifeAmountFor(c.Card),
        GraveyardCastAlternativeCost g => g.LifeCost,
        _ => 0,
    };
}
