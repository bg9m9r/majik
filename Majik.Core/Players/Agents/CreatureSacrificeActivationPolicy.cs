using System.Globalization;
using System.Text.RegularExpressions;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Combat;
using Majik.Core.Costs;
using Majik.Core.Counters;

namespace Majik.Core.Players.Agents;

/// <summary>
/// #4145: the bots' one rule for an activated ability whose cost sacrifices
/// a creature the player chooses (CR 701.21a). Examples: Yawgmoth, Thran
/// Physician's "Pay 1 life, Sacrifice another creature: ...", Vampiric
/// Rites, Viscera Seer, Goblin Bombardment, Carrion Feeder. It weighs, in
/// <see cref="SacrificeTradePolicy.Value"/> points:
/// <list type="bullet">
///   <item>what is given up: the creature the bot would sacrifice
///   (<see cref="SacrificeTradePolicy.LeastValuableFirst{T}"/>), at its
///   <see cref="SacrificeTradePolicy.GiveUpValue"/>. A creature that returns
///   (undying without a +1/+1 counter, persist without a -1/-1 counter;
///   CR 702.93a, 702.79a) gives up nothing and comes back with a counter;</item>
///   <item>the life paid (1 point a life), never paid below
///   <see cref="LifeFloor"/>;</item>
///   <item>what the effect gains, read from its description: a card drawn
///   (<see cref="PointsPerCard"/>), a -1/-1 counter or damage that kills an
///   opposing creature (that creature's <see cref="SacrificeTradePolicy.Value"/>),
///   scry, life gained or an opponent's life lost, a +1/+1 counter.</item>
/// </list>
/// An ability whose effect it cannot read is not judged here (null), and the
/// bot's generic projection scores it.
/// </summary>
public static class CreatureSacrificeActivationPolicy
{
    /// <summary>What a card drawn is worth: about an average two-mana card.</summary>
    public const int PointsPerCard = 4;

    /// <summary>The bot pays no life that would take it below this.</summary>
    public const int LifeFloor = 5;

    /// <summary>What a counter adds: one power and one toughness.</summary>
    private const int CounterBonus = 2;

    private static readonly Regex Draw = Rx(@"\bdraws?\s+(a|one|two|three|\d+)\s+cards?\b");
    private static readonly Regex MinusCounterOnTarget = Rx(@"-1/-1\s+counter\s+on\s+(up\s+to\s+one\s+)?target\s+creature");
    private static readonly Regex DamageAnyTarget = Rx(@"(\d+)\s+damage\s+to\s+any\s+target");
    private static readonly Regex Scry = Rx(@"\bscry\s+(\d+)\b");
    private static readonly Regex GainLife = Rx(@"\bgains?\s+(\d+)\s+life\b");
    private static readonly Regex OpponentLosesLife = Rx(@"\b(target player|each opponent|target opponent)\s+loses\s+(\d+)\s+life\b");
    private static readonly Regex PlusCounterOnSelf = Rx(@"\+1/\+1\s+counter\s+on\s+(it|itself|self|this creature)\b");

    private static Regex Rx(string pattern) =>
        new(pattern, RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The cost of <paramref name="ability"/> that sacrifices a
    /// creature <paramref name="self"/> chooses, or null.</summary>
    public static ISacrificeChoiceCost? CreatureCost(IActivatedAbility ability, Player self) =>
        ability.Costs.OfType<ISacrificeChoiceCost>()
            .FirstOrDefault(c => c.EligiblePermanents(self) is { Count: > 0 } eligible
                // With fewer than the cost asks for, nothing can be given up.
                && eligible.Count >= c.SacrificeCount
                && eligible.All(p => p.IsEffectivelyCreature()));

    /// <summary>The creature the bot would sacrifice: the one its sacrifice
    /// choice puts first.</summary>
    public static Permanent? Fodder(IActivatedAbility ability, Player self) =>
        CreatureCost(ability, self) is { } cost
            ? SacrificeTradePolicy.LeastValuableFirst(cost.EligiblePermanents(self), ability.Source).FirstOrDefault()
            : null;

    /// <summary>A creature that returns to the battlefield when it dies:
    /// undying without a +1/+1 counter, persist without a -1/-1 counter.</summary>
    public static bool ReturnsWhenItDies(Permanent p) =>
        // CR 111.8 — a token that has left the battlefield cannot come back.
        !p.IsToken
        && ((CombatAbilities.HasKeyword(p, "Undying") && p.Counters.Count(CounterType.PlusOnePlusOne) == 0)
        || (CombatAbilities.HasKeyword(p, "Persist") && p.Counters.Count(CounterType.MinusOneMinusOne) == 0));

    /// <summary>
    /// Whether <paramref name="self"/> should activate <paramref name="ability"/>
    /// now. Null when its cost sacrifices no creature or its effect cannot be
    /// read (not judged here).
    /// </summary>
    public static bool? WorthActivating(IActivatedAbility ability, Player self, IReadOnlyList<Player> players) =>
        Net(ability, self, players) is { } net ? net > 0 : null;

    /// <summary>The trade's net worth in <see cref="SacrificeTradePolicy.Value"/>
    /// points (see the class summary), or null when it is not judged here.
    /// Below the life floor it is <see cref="int.MinValue"/>.</summary>
    public static int? Net(IActivatedAbility ability, Player self, IReadOnlyList<Player> players)
    {
        ArgumentNullException.ThrowIfNull(ability);
        ArgumentNullException.ThrowIfNull(self);
        ArgumentNullException.ThrowIfNull(players);
        if (Fodder(ability, self) is not { } fodder) return null;
        if (Gain(ability, self, players) is not { } gain) return null;
        var life = ability.Costs.OfType<AdditionalCost>()
            .Where(c => c.CostType == AdditionalCostType.PayLife)
            .Sum(c => LifeOf(c.Description));
        if (life > 0 && self.LifeTotal - life < LifeFloor) return int.MinValue;
        var givenUp = ReturnsWhenItDies(fodder) ? -CounterBonus : SacrificeTradePolicy.GiveUpValue(fodder);
        return gain - life - givenUp;
    }

    /// <summary>What the ability's effects gain, in points; null when one of
    /// them is not read.</summary>
    private static int? Gain(IActivatedAbility ability, Player self, IReadOnlyList<Player> players)
    {
        if (ability is not ActivatedAbility concrete || concrete.Effects.Count == 0) return null;
        var opposing = players.Where(p => !ReferenceEquals(p, self))
            .SelectMany(p => p.Zones.Battlefield.GetCards()).OfType<Permanent>()
            // CR 613.1d: what is a creature now (an animated land too), at its current toughness.
            .Where(p => p.IsEffectivelyCreature()).ToList();
        int BestKill(int amount) => opposing
            .Where(c => c.GetEffectiveToughness() - c.MarkedDamage <= amount)
            .Select(c => SacrificeTradePolicy.Value(c))
            .DefaultIfEmpty(0)
            .Max();

        var total = 0;
        foreach (var effect in concrete.Effects)
        {
            var text = effect.Description ?? "";
            var read = false;
            if (Draw.Match(text) is { Success: true } d) { total += PointsPerCard * Count(d.Groups[1].Value); read = true; }
            if (MinusCounterOnTarget.IsMatch(text)) { total += BestKill(1); read = true; }
            if (DamageAnyTarget.Match(text) is { Success: true } dmg)
            {
                var n = Count(dmg.Groups[1].Value);
                total += Math.Max(BestKill(n), n);
                read = true;
            }
            if (Scry.Match(text) is { Success: true } s) { total += Count(s.Groups[1].Value); read = true; }
            if (GainLife.Match(text) is { Success: true } g) { total += Count(g.Groups[1].Value); read = true; }
            if (OpponentLosesLife.Match(text) is { Success: true } l) { total += Count(l.Groups[2].Value); read = true; }
            if (PlusCounterOnSelf.IsMatch(text)
                || (ability.Source is ICard source
                    && text.Contains("+1/+1 counter on " + source.Name, StringComparison.OrdinalIgnoreCase)))
            {
                total += CounterBonus;
                read = true;
            }
            if (!read) return null;
        }
        return total;
    }

    private static int Count(string word) => word.ToLowerInvariant() switch
    {
        "a" or "one" => 1,
        "two" => 2,
        "three" => 3,
        var n => int.Parse(n, CultureInfo.InvariantCulture),
    };

    private static int LifeOf(string? description) =>
        Regex.Match(description ?? "", @"\d+") is { Success: true } m
            ? int.Parse(m.Value, CultureInfo.InvariantCulture)
            : 1;
}
