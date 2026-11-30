using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.ValueObjects;

namespace Majik.Core.Costs;

/// <summary>
/// #3949 — one way to pay with mana abilities that cost mana (a filter land's
/// {R/G}, a Signet's {1}): the abilities chosen from those sources, the
/// sources left to pay the rest (each with only its abilities that cost no
/// mana) and what those must pay. <see cref="Targets"/> are plain costs: the
/// cost minus the chosen abilities' mana, plus the mana those abilities cost
/// (CR 605.1, 107.4e).
/// </summary>
/// <param name="Costed">The chosen abilities, by source index.</param>
/// <param name="Rest">The source indices the rest is paid from.</param>
/// <param name="RestOptions">Their abilities that cost no mana, aligned with
/// <paramref name="Rest"/> (never empty).</param>
/// <param name="Targets">What the rest must pay with the floating mana: any
/// one of them.</param>
internal sealed record CostedPlan(
    IReadOnlyList<(int Source, IManaAbility Ability)> Costed,
    IReadOnlyList<int> Rest,
    IReadOnlyList<IReadOnlyList<IManaAbility>> RestOptions,
    IReadOnlyList<ManaCost> Targets);

public sealed partial class ManaPaymentResolver
{
    /// <summary>The most combinations of mana-costing abilities one payment
    /// check tries. Each source with such abilities multiplies them; a board
    /// past the limit is checked with fewer of them, which can only refuse a
    /// payable cost, never accept an unpayable one.</summary>
    internal const int CostedPlanLimit = 256;

    /// <summary>Whether any of <paramref name="options"/> costs mana to activate.</summary>
    internal static bool AnyCostsMana(IReadOnlyList<IReadOnlyList<IManaAbility>> options)
    {
        foreach (var source in options)
            foreach (var a in source)
                if (a.ExtraCost?.Mana is not null) return true;
        return false;
    }

    /// <summary>
    /// #3949 — the ways to pay <paramref name="cost"/> from sources listed as
    /// the abilities each can use (<paramref name="options"/>), when some of
    /// them cost mana. An ability that costs mana is activated after the
    /// others, its cost paid from the pool (CR 605.3a, 601.2g); its own mana
    /// pays only the spell's cost, never its own or another such ability's
    /// cost (a chain of filter lands is not tried: that can only refuse a
    /// payable cost). The first plan uses none of them; then plans with one,
    /// two, ... (fewest first). Sources whose every ability costs mana are
    /// left out of a plan that does not choose them, so
    /// <paramref name="everySource"/> plans (named sources) choose them all.
    /// </summary>
    internal static IEnumerable<CostedPlan> CostedPlans(
        IReadOnlyList<IReadOnlyList<IManaAbility>> options, ManaCost cost, bool everySource)
    {
        var free = new List<IReadOnlyList<IManaAbility>>(options.Count);
        var costed = new List<(int Source, IReadOnlyList<IManaAbility> Abilities)>();
        for (var i = 0; i < options.Count; i++)
        {
            free.Add(options[i].Where(a => a.ExtraCost?.Mana is null).ToList());
            var withCost = options[i].Where(a => a.ExtraCost?.Mana is not null).ToList();
            if (withCost.Count > 0) costed.Add((i, withCost));
        }
        // A Phyrexian pip's choice is the payment's (#3885): no plan with costed abilities.
        var maxChosen = cost.PhyrexianPips.Count > 0 ? 0 : costed.Count;
        var tried = 0;
        for (var size = 0; size <= maxChosen; size++)
        {
            foreach (var chosen in Choose(costed, size))
            {
                if (++tried > CostedPlanLimit) yield break;
                if (BuildPlan(chosen) is { } plan) yield return plan;
            }
        }

        CostedPlan? BuildPlan(IReadOnlyList<(int Source, IManaAbility Ability)> chosen)
        {
            var rest = new List<int>();
            var restOptions = new List<IReadOnlyList<IManaAbility>>();
            for (var i = 0; i < options.Count; i++)
            {
                if (chosen.Any(c => c.Source == i)) continue;
                if (free[i].Count == 0)
                {
                    if (everySource) return null; // a named source must pay
                    continue;
                }
                rest.Add(i);
                restOptions.Add(free[i]);
            }
            if (chosen.Count == 0) return new CostedPlan(chosen, rest, restOptions, new[] { cost });
            var produced = ManaCost.Zero;
            var paid = ManaCost.Zero;
            foreach (var (_, ability) in chosen)
            {
                produced = produced.Combine(ability.ManaGenerated);
                paid = paid.Combine(ability.ExtraCost!.Mana!);
            }
            var targets = new List<ManaCost>();
            foreach (var plain in cost.HybridResolutions())
            {
                var remaining = plain.RemainingAfterSpending(produced);
                foreach (var plainPaid in paid.HybridResolutions())
                {
                    var target = remaining.Combine(plainPaid);
                    if (!targets.Contains(target)) targets.Add(target);
                }
            }
            return new CostedPlan(chosen, rest, restOptions, targets);
        }
    }

    private static IEnumerable<IReadOnlyList<(int Source, IManaAbility Ability)>> Choose(
        IReadOnlyList<(int Source, IReadOnlyList<IManaAbility> Abilities)> costed, int size)
    {
        if (size == 0)
        {
            yield return Array.Empty<(int, IManaAbility)>();
            yield break;
        }
        var stack = new List<(int Source, IManaAbility Ability)>(size);
        foreach (var plan in Walk(0)) yield return plan;

        IEnumerable<IReadOnlyList<(int Source, IManaAbility Ability)>> Walk(int from)
        {
            if (stack.Count == size)
            {
                yield return stack.ToList();
                yield break;
            }
            for (var s = from; s <= costed.Count - (size - stack.Count); s++)
            {
                foreach (var ability in costed[s].Abilities)
                {
                    stack.Add((costed[s].Source, ability));
                    foreach (var plan in Walk(s + 1)) yield return plan;
                    stack.RemoveAt(stack.Count - 1);
                }
            }
        }
    }

    /// <summary>
    /// #3949 — <see cref="CheckPayFrom"/> for sources listed as their
    /// abilities, charging the mana an ability costs (<see cref="CostedPlans"/>).
    /// The legal-action offer's check.
    /// </summary>
    internal static PaymentCheck CheckPayFromAbilities(ManaPool pool, IReadOnlyList<IReadOnlyList<IManaAbility>> options, ManaCost cost)
    {
        if (!AnyCostsMana(options)) return CheckPayFrom(pool, Outputs(options), cost);
        var unknown = false;
        foreach (var plan in CostedPlans(options, cost, everySource: false))
        {
            var outputs = Outputs(plan.RestOptions);
            foreach (var target in plan.Targets)
            {
                var check = CheckPayFrom(pool, outputs, target);
                if (check == PaymentCheck.Pays) return PaymentCheck.Pays;
                unknown |= check == PaymentCheck.Unknown;
            }
        }
        return unknown ? PaymentCheck.Unknown : PaymentCheck.CannotPay;
    }

    /// <summary>
    /// #3949 — the pool after activating <paramref name="abilities"/> in order:
    /// each one's mana cost is paid from the pool first (as its payer does,
    /// <see cref="ManaAbilityCosts.PayMana"/>), then its mana added. Null when
    /// a cost cannot be paid then.
    /// </summary>
    /// <summary>
    /// #4023 — auto-pay cannot pay <paramref name="cost"/>, and only because the
    /// sources that would pay it cost <paramref name="payer"/> their last life
    /// (<see cref="CostsLastLife"/>): naming them pays it. The question an
    /// agent asks before naming sources for that reason.
    /// </summary>
    public bool AutoPayDeclinesOnlyForLastLife(Players.Player payer, ManaCost cost)
    {
        ArgumentNullException.ThrowIfNull(payer);
        ArgumentNullException.ThrowIfNull(cost);
        return payer.AutoPayKeepsLastLife
            && !payer.ManaPool.CanPay(cost)
            && !TryAutoSelectSources(payer, cost, out _)
            && TrySelectSourcesAllowing(payer, cost, a => CostsLastLife(a, payer) && !a.CostSacrificesOrDiscards, out _);
    }

    internal static ManaPool? PoolAfter(ManaPool pool, IEnumerable<IManaAbility> abilities)
    {
        foreach (var ability in abilities)
        {
            if (ability.ExtraCost?.Mana is { } manaCost)
            {
                var (after, ok) = pool.Pay(manaCost);
                if (!ok) return null;
                pool = after;
            }
            pool = pool.Add(ability.ManaGenerated);
        }
        return pool;
    }

    /// <summary>
    /// Whether <paramref name="ability"/> may be used by a payment that has not
    /// made its mana yet: an ability that costs mana is judged by its source
    /// alone (untapped and on the battlefield), since the mana for its cost is
    /// made by the payment's other sources first; any other by
    /// <see cref="IManaAbility.CanActivate"/>.
    /// </summary>
    internal static bool CouldActivate(IManaAbility ability)
    {
        if (ability.ExtraCost?.Mana is not null)
            return ability.Source is not Permanent p || (!p.IsTapped && p.Zone == Zones.ZoneType.Battlefield);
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

    /// <summary>
    /// #3949 — one ability per named source (every one used) that pays
    /// <paramref name="cost"/> when some of them cost mana: the abilities that
    /// cost no mana first, then those that do, so their cost is paid from the
    /// mana already made. The order is checked against the pool exactly as the
    /// activations will pay it (<see cref="PoolAfter"/>). Null when none pays.
    /// </summary>
    private static List<IManaAbility>? PickWithCostedAbilities(
        IReadOnlyList<IReadOnlyList<IManaAbility>> options, ManaPool pool, ManaCost cost)
    {
        foreach (var plan in CostedPlans(options, cost, everySource: true))
        {
            foreach (var target in plan.Targets)
            {
                if (AssignAbilities(plan.RestOptions, pool, target) is not { } rest) continue;
                var ordered = rest.Concat(plan.Costed.Select(c => c.Ability)).ToList();
                if (PoolAfter(pool, ordered) is { } after && after.CanPay(cost)) return ordered;
            }
        }
        return null;
    }
}
