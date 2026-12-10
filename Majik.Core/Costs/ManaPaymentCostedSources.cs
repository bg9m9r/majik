using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Mana;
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
/// one of them. When the plan chooses an ability that costs mana, the rest
/// pays it from the floating mana that is not restricted to a spell.</param>
/// <param name="SpellOnly">#4094 — rest sources fixed to an ability whose
/// mana is restricted to a spell (Cavern of Souls' coloured mana): that mana
/// pays only the spell's cost, never a chosen ability's (CR 106.4, 106.6), so
/// it is taken off <paramref name="Targets"/> already and is not in
/// <paramref name="Rest"/>.</param>
internal sealed record CostedPlan(
    IReadOnlyList<(int Source, IManaAbility Ability)> Costed,
    IReadOnlyList<int> Rest,
    IReadOnlyList<IReadOnlyList<IManaAbility>> RestOptions,
    IReadOnlyList<ManaCost> Targets,
    IReadOnlyList<(int Source, IManaAbility Ability)> SpellOnly);

public sealed partial class ManaPaymentResolver
{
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
        IReadOnlyList<IReadOnlyList<IManaAbility>> options, ManaCost cost, bool everySource, ManaCost spellOnlyFloating, ManaCounts forCosts)
    {
        var free = new List<IReadOnlyList<IManaAbility>>(options.Count);
        var costed = new List<(int Source, IReadOnlyList<IManaAbility> Abilities)>();
        for (var i = 0; i < options.Count; i++)
        {
            free.Add(options[i].Where(a => a.ExtraCost?.Mana is null).ToList());
            var withCost = options[i].Where(a => a.ExtraCost?.Mana is not null).ToList();
            if (withCost.Count > 0) costed.Add((i, withCost));
        }
        // Each chosen filter in a minimal plan pays at least one spell pip:
        // their output cannot fund another filter in this planner.
        var maxChosen = everySource ? costed.Count : Math.Min(costed.Count, cost.TotalValue);
        if (cost.PhyrexianPips.Count > 0) maxChosen = 0;
        // A chosen filter forgoes its free output and needs its own activation
        // cost. Even with perfect colors, the free sources and floating pool
        // cannot finance more than this many of the cheapest activations.
        var freeOutput = free.Select(group => group.Count == 0 ? 0 : group.Max(a => a.ManaGenerated.TotalValue)).ToArray();
        var funds = forCosts.Total + freeOutput.Sum();
        var prices = costed.Select(c => freeOutput[c.Source] + c.Abilities.Min(a => a.ExtraCost!.Mana!.CheapestTotal)).Order();
        var funded = 0;
        foreach (var price in prices)
        {
            funds -= price;
            if (funds < 0) break;
            funded++;
        }
        maxChosen = Math.Min(maxChosen, funded);
        var minChosen = everySource ? free.Count(group => group.Count == 0) : 0;
        for (var size = minChosen; size <= maxChosen; size++)
        {
            foreach (var chosen in Choose(costed, size))
            {
                foreach (var plan in BuildPlans(chosen))
                    yield return plan;
            }
        }

        IEnumerable<CostedPlan> BuildPlans(IReadOnlyList<(int Source, IManaAbility Ability)> chosen)
        {
            var rest = new List<int>();
            var restOptions = new List<IReadOnlyList<IManaAbility>>();
            // #4094 — a source with an ability whose mana is restricted to a
            // spell: that mana cannot pay a chosen ability's cost. Each plan
            // fixes the source to one such ability (its mana pays the spell
            // only) or keeps it to its other abilities.
            var restricted = new List<(int Source, IReadOnlyList<IManaAbility> Feeding, IReadOnlyList<IManaAbility> SpellOnly)>();
            for (var i = 0; i < options.Count; i++)
            {
                if (chosen.Any(c => c.Source == i)) continue;
                if (free[i].Count == 0)
                {
                    if (everySource) yield break; // a named source must pay
                    continue;
                }
                var spellOnly = chosen.Count == 0 ? new List<IManaAbility>() : free[i].Where(a => !Feeds(a, chosen)).ToList();
                if (spellOnly.Count > 0)
                {
                    restricted.Add((i, free[i].Where(a => Feeds(a, chosen)).ToList(), spellOnly));
                    continue;
                }
                rest.Add(i);
                restOptions.Add(free[i]);
            }
            if (chosen.Count == 0)
            {
                yield return new CostedPlan(chosen, rest, restOptions, new[] { cost }, Array.Empty<(int, IManaAbility)>());
                yield break;
            }
            var produced = spellOnlyFloating;
            var paid = ManaCost.Zero;
            foreach (var (_, ability) in chosen)
            {
                produced = produced.Combine(ability.ManaGenerated);
                paid = paid.Combine(ability.ExtraCost!.Mana!);
            }
            foreach (var variant in Variants(0, new List<(int, IManaAbility)>(), new List<int>(), new List<IReadOnlyList<IManaAbility>>()))
                yield return variant;

            IEnumerable<CostedPlan> Variants(int r, List<(int Source, IManaAbility Ability)> fixedSpellOnly,
                List<int> feeding, List<IReadOnlyList<IManaAbility>> feedingOptions)
            {
                if (r == restricted.Count)
                {
                    var spent = produced;
                    var availableForCosts = ManaCost.Zero;
                    foreach (var (_, ability) in fixedSpellOnly)
                    {
                        var output = ManaCounts.Of(ability.ManaGenerated);
                        var feedingMana = ManaCounts.Of(FeedOutput(ability, chosen));
                        spent = spent.Combine(ManaCost.FromPool(output.Remove(feedingMana)));
                        availableForCosts = availableForCosts.Combine(ManaCost.FromPool(feedingMana));
                    }
                    var targets = new List<ManaCost>();
                    foreach (var plain in cost.HybridResolutions())
                    {
                        var remaining = plain.RemainingAfterSpending(spent);
                        foreach (var plainPaid in paid.HybridResolutions())
                        {
                            var target = remaining.Combine(plainPaid).RemainingAfterSpending(availableForCosts);
                            if (!targets.Contains(target)) targets.Add(target);
                        }
                    }
                    yield return new CostedPlan(chosen, rest.Concat(feeding).ToList(), restOptions.Concat(feedingOptions).ToList(),
                        targets, fixedSpellOnly.ToList());
                    yield break;
                }
                var (source, feeds, only) = restricted[r];
                foreach (var ability in only)
                {
                    fixedSpellOnly.Add((source, ability));
                    foreach (var v in Variants(r + 1, fixedSpellOnly, feeding, feedingOptions)) yield return v;
                    fixedSpellOnly.RemoveAt(fixedSpellOnly.Count - 1);
                }
                if (feeds.Count > 0)
                {
                    feeding.Add(source);
                    feedingOptions.Add(feeds);
                    foreach (var v in Variants(r + 1, fixedSpellOnly, feeding, feedingOptions)) yield return v;
                    feeding.RemoveAt(feeding.Count - 1);
                    feedingOptions.RemoveAt(feedingOptions.Count - 1);
                }
                else if (!everySource)
                {
                    foreach (var v in Variants(r + 1, fixedSpellOnly, feeding, feedingOptions)) yield return v;
                }
            }
        }
    }

    /// <summary>#4094 — whether <paramref name="ability"/>'s mana may pay the
    /// cost of each of <paramref name="chosen"/> (CR 106.4, 106.6): its mana
    /// is unrestricted, or its restriction permits an ability of each one's
    /// source. Mana restricted to a spell never does.</summary>
    private static bool Feeds(IManaAbility ability, IReadOnlyList<(int Source, IManaAbility Ability)> chosen) =>
        FeedOutput(ability, chosen).Equals(ability.ManaGenerated);

    private static ManaCost FeedOutput(IManaAbility ability, IReadOnlyList<(int Source, IManaAbility Ability)> chosen)
    {
        if (ability is not ProjectedManaAbility projected)
            return chosen.All(c => ManaSpendContext.ForAbilityCost(c.Ability.Source as ICard).Permits(ability.SpendRestriction))
                ? ability.ManaGenerated : ManaCost.Zero;
        return ManaCost.FromPool(ManaPool.CountOf(projected.SpendableUnits.Where(u =>
            chosen.All(c => u.CanSpendOn(ManaSpendContext.ForAbilityCost(c.Ability.Source as ICard))))));
    }

    /// <summary>#4094 — the mana in <paramref name="pool"/> that is restricted
    /// (CR 106.4): what it holds beyond <paramref name="unrestricted"/>, the
    /// payer's floating mana that carries no restriction.</summary>
    internal static ManaCounts RestrictedPart(ManaCounts pool, ManaCounts unrestricted) =>
        pool.Remove(unrestricted);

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
    /// #3949 — <see cref="CanPayFrom"/> for sources listed as their
    /// abilities, charging the mana an ability costs (<see cref="CostedPlans"/>).
    /// The legal-action offer's check.
    /// </summary>
    internal static bool CanPayFromAbilities(ManaCounts pool, IReadOnlyList<IReadOnlyList<IManaAbility>> options, ManaCost cost,
        ManaCounts? unrestricted = null)
    {
        if (!AnyCostsMana(options)) return CanPayFrom(pool, Outputs(options), cost);
        // #4094 — a chosen ability's cost is paid only from floating mana with
        // no restriction; the rest of the pool pays the spell.
        var forCosts = unrestricted ?? pool;
        var spellOnly = ManaCost.FromPool(RestrictedPart(pool, forCosts));
        foreach (var plan in CostedPlans(options, cost, everySource: false, spellOnly, forCosts))
        {
            var outputs = Outputs(plan.RestOptions);
            foreach (var target in plan.Targets)
            {
                if (CanPayFrom(plan.Costed.Count == 0 ? pool : forCosts, outputs, target)) return true;
            }
        }
        return false;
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

    internal static ManaCounts? PoolAfter(ManaCounts pool, IEnumerable<IManaAbility> abilities) =>
        PoolAfter(pool, pool, abilities);

    /// <summary>
    /// #3949, #4094 — the pool after activating <paramref name="abilities"/>
    /// in order, or null when one's mana cost cannot be paid. A cost is paid
    /// only from mana it may be spent on (CR 106.4, 106.6, 605.3a): the
    /// floating mana with no restriction (<paramref name="unrestricted"/>)
    /// and the unrestricted mana the abilities make; mana restricted to a
    /// spell is kept for the spell.
    /// </summary>
    internal static ManaCounts? PoolAfter(ManaCounts pool, ManaCounts unrestricted, IEnumerable<IManaAbility> abilities)
    {
        var list = abilities as IReadOnlyList<IManaAbility> ?? abilities.ToList();
        var costedSources = list.Where(a => a.ExtraCost?.Mana is not null).Select(a => (0, a)).ToList();
        var forCosts = unrestricted;
        var spellOnly = RestrictedPart(pool, unrestricted);
        foreach (var ability in list)
        {
            if (ability.ExtraCost?.Mana is { } manaCost)
            {
                var (after, ok) = forCosts.Pay(manaCost);
                if (!ok) return null;
                forCosts = after;
            }
            var feeding = FeedOutput(ability, costedSources);
            forCosts = forCosts.Add(feeding);
            spellOnly = spellOnly.Add(ManaCost.FromPool(ManaCounts.Of(ability.ManaGenerated).Remove(ManaCounts.Of(feeding))));
        }
        return forCosts.Add(spellOnly);
    }

    internal static bool CouldActivate(IManaAbility ability)
    {
        // CR 605.1a, 602.5 — a mana ability a static says can't be activated is not a source,
        // whatever it costs: this branch skips CanActivate, so it asks the restriction itself.
        if (Majik.Core.Rules.ActivatedAbilityRestrictions.IsManaAbilityRestricted(ability)) return false;
        // CR 602.5b — nor is one that has had its activation this turn.
        if (ability.IsUsedUpThisTurn) return false;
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
        IReadOnlyList<IReadOnlyList<IManaAbility>> options, ManaCounts pool, ManaCounts unrestricted, ManaCost cost)
    {
        var spellOnly = ManaCost.FromPool(RestrictedPart(pool, unrestricted));
        foreach (var plan in CostedPlans(options, cost, everySource: true, spellOnly, unrestricted))
        {
            var planPool = plan.Costed.Count == 0 ? pool : unrestricted;
            foreach (var target in plan.Targets)
            {
                if (AssignAbilities(plan.RestOptions, planPool, target) is not { } rest) continue;
                var ordered = rest.Concat(plan.SpellOnly.Select(f => f.Ability)).Concat(plan.Costed.Select(c => c.Ability)).ToList();
                if (PoolAfter(pool, unrestricted, ordered) is { } after && after.CanPay(cost)) return ordered;
            }
        }
        return null;
    }
}
