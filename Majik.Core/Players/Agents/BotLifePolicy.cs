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
    /// payment would take <paramref name="self"/> to 0 or less.</summary>
    public static bool Refuses(PriorityAction action, Player self) =>
        Rules.LifePayment.IsLethal(self, LifePaidBy(action));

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
        PayLifeEqualToManaValueAlternativeCost => PayLifeEqualToManaValueAlternativeCost.LifeAmountFor(c.Card),
        _ => 0,
    };
}
