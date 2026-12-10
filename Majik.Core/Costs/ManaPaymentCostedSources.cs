using System.Numerics;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Mana;
using Majik.Core.ValueObjects;

namespace Majik.Core.Costs;

/// <summary>CR 601.2g–h, 605.3a. A search result contains the actual
/// activations, including the units spent to activate each filter.</summary>
public sealed partial class ManaPaymentResolver
{
    internal static List<IManaAbility>? FindPayment(ManaPool opening, IReadOnlyList<IReadOnlyList<IManaAbility>> options,
        ManaCost cost, ManaSpendContext? spend, bool everySource, int required = -1, bool manual = false)
    {
        var counts = spend is { } context ? opening.CountsFor(context) : opening.Counts;
        bool Direct(IManaAbility a) => !manual || cost.HybridResolutions().Any(plain => Helps(plain, [], counts, a.ManaGenerated));
        var free = options.Select(group => (IReadOnlyList<IManaAbility>)group.Where(a =>
            a.ExtraCost?.Mana is null && a is not ProjectedManaAbility { ManaGenerated.IsZero: true } && Direct(a)).ToArray()).ToArray();
        var outputs = Outputs(free);
        List<IManaAbility>? best = null;
        foreach (var plain in cost.HybridResolutions())
        {
            if (SearchPayment(outputs, counts, plain, everySource, required) is not { } picks) continue;
            var selected = new List<IManaAbility>();
            for (var i = 0; i < picks.Length; i++)
                if (picks[i] >= 0) selected.Add(free[i][picks[i]]);
            if (best is null || selected.Count < best.Count
                || (cost.HasSpendColors && selected.Count == best.Count
                    && ChoiceCount(selected) < ChoiceCount(best))) best = selected;
        }
        static int ChoiceCount(IEnumerable<IManaAbility> steps) =>
            steps.OfType<ProjectedManaAbility>().Sum(a => a.Bundle.Choices.Count);

        if (best != null || !options.Any(group => group.Any(a => a.ExtraCost?.Mana is not null))) return best;

        // Ignoring activation prices gives an upper bound on spell mana.
        var optimistic = Outputs(options);
        if (!cost.HybridResolutions().Any(plain => SearchPayment(optimistic, counts, plain, everySource: true) != null))
            return null;

        var capacity = options.Select(group => Math.Max(0, group.Max(a =>
            ProjectedManaAbility.UnitsOf(a).Count - (a.ExtraCost?.Mana?.CheapestTotal ?? 0)))).ToArray();
        var total = capacity.Sum();
        var largest = Math.Max(1, capacity.Max());
        if (opening.Total + total < cost.CheapestTotal) return null;
        var used = new bool[options.Count];
        var path = new List<IManaAbility>();
        // Restricted units keep their identities. When all the units are
        // unrestricted, only colour counts affect future affordability.
        bool countsOnly = !manual && opening.Units.All(u => u.Restriction is null)
            && options.All(group => group.All(a => ProjectedManaAbility.UnitsOf(a).All(u => u.Restriction is null)));
        var failed = new HashSet<(BigInteger Used, int FreeFrom, int Left, ManaCounts Pool)>();
        var min = Math.Max(1, (cost.CheapestTotal - opening.Total + largest - 1) / largest);
        for (var length = everySource ? options.Count : min; length <= options.Count; length++)
            if (Visit(opening, length, 0, BigInteger.Zero, total)) return path;
        return null;

        // A named source may produce surplus, but it must offer mana for a
        // remaining spell pip or for an activation actually in this plan.
        bool AllCanHelp()
        {
            var spentOnFilters = path.OfType<ProjectedManaAbility>().Where(p => p.ActivationPayment != null)
                .SelectMany(p => p.ActivationPayment!).ToList();
            var floating = opening.Units.ToList();
            foreach (var unit in spentOnFilters) floating.Remove(unit);
            var available = ManaPool.CountOf(floating.Where(u => spend is null || u.CanSpendOn(spend.Value)));
            for (var i = path.Count - 1; i >= 0; i--)
            {
                var output = ProjectedManaAbility.UnitsOf(path[i]);
                var feeds = path.Skip(i + 1).OfType<ProjectedManaAbility>().Any(p =>
                    p.ActivationPayment?.Any(output.Contains) == true);
                if (feeds) continue;
                var direct = ManaCost.FromPool(ManaPool.CountOf(output.Where(u => spend is null || u.CanSpendOn(spend.Value))));
                if (direct.IsZero || !cost.HybridResolutions().Any(plain => Helps(plain, [], available, direct))) return false;
            }
            return true;
        }

        bool Visit(ManaPool pool, int left, int firstFree, BigInteger mask, int remaining)
        {
            if (left == 0)
                return (required < 0 || used[required]) && (spend is { } sc ? pool.CountsFor(sc) : pool.Counts).CanPay(cost)
                    && (!manual || AllCanHelp());

            if (pool.Total + Math.Min(remaining, largest * left) < cost.CheapestTotal) return false;
            var key = (mask, firstFree, left, countsOnly ? pool.Counts : default);
            if (countsOnly && failed.Contains(key)) return false;
            for (var i = 0; i < options.Count; i++)
            {
                if (used[i]) continue;
                foreach (var ability in options[i])
                {
                    // Free producers commute. Choose them in board order before
                    // filters, which can follow one another in any order.
                    var filter = ability.ExtraCost?.Mana != null;
                    if (!filter && i < firstFree) continue;
                    foreach (var (step, after) in Payments.Payment.ActivateFrom(pool, ability))
                    {
                        path.Add(step);
                        used[i] = true;
                        if (Visit(after, left - 1, filter ? options.Count : i + 1, mask | (BigInteger.One << i), remaining - capacity[i])) return true;
                        used[i] = false;
                        path.RemoveAt(path.Count - 1);
                    }
                }
            }
            if (countsOnly && failed.Count < EffectiveSearchBudget) failed.Add(key);
            return false;
        }
    }

    public bool AutoPayDeclinesOnlyForLastLife(Players.Player payer, ManaCost cost)
    {
        ArgumentNullException.ThrowIfNull(payer);
        ArgumentNullException.ThrowIfNull(cost);
        return payer.AutoPayKeepsLastLife
            && !payer.ManaPool.CanPay(cost)
            && !TryAutoSelectSources(payer, cost, out _)
            && TrySelectSourcesAllowing(payer, cost, a => CostsLastLife(a, payer) && !a.CostSacrificesOrDiscards, out _);
    }

    internal static bool CouldActivate(IManaAbility ability)
    {
        // CR 605.1a, 602.5 — a mana ability a static says can't be activated is not a source,
        // whatever it costs: this branch skips CanActivate, so it asks the restriction itself.
        if (Majik.Core.Rules.ActivatedAbilityRestrictions.IsManaAbilityRestricted(ability)) return false;
        // CR 602.5b — nor is one that has had its activation this turn.
        if (ability.IsUsedUpThisTurn) return false;
        if (ability.ExtraCost is { Mana: not null } price)
            return (!ability.TapsAsCost || SummoningSicknessTapGate.CanTapForAbility(ability.Source))
                && price.Energy <= ability.Controller.EnergyCounters
                && (price.Life == 0 || price.DamageToController > 0 || Rules.LifePayment.CanPay(ability.Controller, price.Life))
                && (ability.Source is not Permanent p || (!p.IsTapped && p.Zone == Zones.ZoneType.Battlefield));
        try { return ability.CanActivate(); }
        catch (InvalidOperationException) { return false; }
    }

    /// <summary>CR 119.4, 119.8 — whether activating <paramref name="ability"/>
    /// would cost <paramref name="payer"/> their last life (life paid, or the
    /// damage a painland deals) when they keep it from auto-pay
    /// (<see cref="Players.Player.AutoPayKeepsLastLife"/>, a person's seat).
    /// Auto-pay does not choose it; the player may name it.</summary>
    internal static bool CostsLastLife(IManaAbility ability, Players.Player payer) =>
        payer.AutoPayKeepsLastLife && ManaAbilityCosts.LifeCost(ability) is var life && life > 0 && life >= payer.LifeTotal;

}
