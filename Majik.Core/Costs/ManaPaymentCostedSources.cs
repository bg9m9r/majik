using System.Text;
using Majik.Core.Payments;
using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Mana;
using Majik.Core.ValueObjects;

namespace Majik.Core.Costs;

/// <summary>CR 601.2g–h, 605.3a. A search result contains the actual
/// activations, including the units spent to activate each filter.</summary>
public sealed partial class ManaPaymentResolver
{
    internal static List<IManaAbility>? FindPayment(ManaPool opening, IReadOnlyList<IReadOnlyList<IManaAbility>> options,
        ManaCost cost, ManaSpendContext? spend, bool everySource, int required = -1, bool manual = false,
        bool keepLastLife = false, int reservedLife = 0)
    {
        // The suffix table is the compact form of the same search when one-shot
        // sources do not compete for any resource. No ordering can change its verdict.
        if (spend?.ObjectCosts is not null && options.FirstOrDefault(g => g.Count > 0)?[0].Controller is { } owner)
            spend = spend.Value.ReadEligibility(owner);
        if (spend is { ObjectCosts: not null } or { ReservedLife: > 0 } || reservedLife > 0)
        {
            var payer = options.FirstOrDefault(group => group.Count != 0)?[0].Controller;
            if (payer != null && !ManaPaymentState.Start(payer, opening).CanFinish(spend, reservedLife, keepLastLife))
                return null;
        }
        if (HasRepeatedSources(options) || spend?.HasTapChoices == true)
            return FindOrderedPayment(opening, options, cost, spend, everySource, required, manual, keepLastLife, reservedLife);
        var ordered = HasSharedResources(options, spend);
        var counts = spend is { } context ? opening.CountsFor(context) : opening.Counts;
        bool Direct(IManaAbility a) => !manual || cost.HybridResolutions().Any(plain => Helps(plain, counts, ProjectedManaAbility.CountsOf(a)));
        var free = options.Select(group => (IReadOnlyList<IManaAbility>)group.Where(a =>
            a.ExtraCost?.Mana is null && a is not ProjectedManaAbility { ManaGenerated.IsZero: true } && Direct(a)
            && (!ordered || a.TapsAsCost && !a.CostSacrificesOnlyItsSource && !ManaPaymentState.NeedsTracking(a)))
            .ToArray()).ToArray();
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

        if (best != null) return best;
        var filters = options.Any(group => group.Any(a => a.ExtraCost?.Mana is not null));
        if (!ordered && !filters) return null;
        if (!options.Any(g => ManaPaymentState.CanUseMoreThanOnce(g) || g.Any(ManaPaymentState.HasVariableOutput)))
        {
            // Ignoring activation prices and resource conflicts is an upper
            // bound. If even that cannot pay, ordering cannot help.
            var optimistic = Outputs(options);
            if (!cost.HybridResolutions().Any(plain => SearchPayment(optimistic, counts, plain, everySource, required) != null))
                return null;
        }

        return FindOrderedPayment(opening, options, cost, spend, everySource, required, manual, keepLastLife, reservedLife);
    }

    internal static bool NeedsOrderedSearch(IReadOnlyList<IReadOnlyList<IManaAbility>> options, ManaSpendContext? spend = null) =>
        spend?.HasTapChoices == true || HasSharedResources(options, spend) || HasRepeatedSources(options);

    private static bool HasSharedResources(IReadOnlyList<IReadOnlyList<IManaAbility>> options, ManaSpendContext? spend) =>
        options.Any(group => group.Any(ManaPaymentState.NeedsTracking) || ManaPaymentState.CanUseMoreThanOnce(group))
        || (spend is { ObjectCosts: not null } && options.Any(group => group.Any(a => a.CostSacrificesOnlyItsSource)));

    private static bool HasRepeatedSources(IReadOnlyList<IReadOnlyList<IManaAbility>> options)
    {
        var sources = new HashSet<object>(ReferenceEqualityComparer.Instance);
        return options.Any(group => group.Count != 0 && !sources.Add(group[0].Source));
    }

    private static List<IManaAbility>? FindOrderedPayment(ManaPool opening,
        IReadOnlyList<IReadOnlyList<IManaAbility>> options, ManaCost cost, ManaSpendContext? spend,
        bool everySource, int required, bool manual, bool keepLastLife, int reservedLife)
    {
        LastSearchStates = 0;
        if (options.Where((group, index) => everySource || index == required).Any(group => group.Count == 0))
            return null;
        var groups = options.Select((group, index) => (group, index)).Where(item => item.group.Count != 0)
            .GroupBy(item => (ICard)item.group[0].Source)
            .Select(bySource => (Source: bySource.Key, Abilities: bySource.First().group,
                Required: everySource ? bySource.Count() : bySource.Any(g => g.index == required) ? 1 : 0)).ToArray();
        if (groups.Length == 0)
            return Count(opening).CanPay(cost) ? [] : null;

        var payer = groups[0].Abilities[0].Controller;
        var initial = ManaPaymentState.Start(payer, opening);
        var pending = groups.ToDictionary(group => group.Source, group => group.Required);
        var path = new List<IManaAbility>();
        List<IManaAbility>? best = null;
        var failed = new Dictionary<string, int>();
        var active = new HashSet<string>();
        var witnessOnly = manual && required >= 0;
        var depthLimit = int.MaxValue;
        var ordinals = new Dictionary<object, int>();
        var restrictions = new Dictionary<SpendRestriction, int>();
        var filters = groups.SelectMany(g => g.Abilities).Where(a => a.ExtraCost?.Mana is { IsZero: false }).ToArray();
        var filterSpends = filters.Select(a => ManaSpendContext.ForAbilityCost(a.Source as ICard)).Distinct().ToArray();
        var priceLimit = filters.Select(a => a.ExtraCost!.Mana!.MaximumManaPayment).DefaultIfEmpty(0).Max();
        // One useful set of mana per required symbol, with enough reserve for
        // the largest filter and the one-shot filters that could feed it.
        var reserve = cost.MaximumManaPayment + priceLimit * (groups.Length + 1);

        // Identical tokens may be interchangeable as sacrifices for the same
        // eligibility tests. Keep mana producers distinct for future activations.
        var producers = groups.Select(group => group.Source).ToHashSet();
        var sacrificeCosts = groups.SelectMany(g => g.Abilities)
            .Select(ManaPaymentState.SacrificeOf).OfType<ISacrificeChoiceCost>().Distinct().ToArray();
        var sacrificeEligible = sacrificeCosts.Concat((spend?.ObjectCosts ?? []).Select(e => e.Cost).OfType<ISacrificeChoiceCost>())
            .Select(c => c.EligiblePermanents(payer).ToHashSet()).ToArray();
        var groupSensitive = sacrificeCosts.Cast<object>().Concat((spend?.ObjectCosts ?? []).Select(e => e.Cost))
            .OfType<IObjectSelectionCost>().Any(c => c.Selection.HasGroupConditions);
        var nominated = spend?.ObjectNominations?.Values.SelectMany(choice => choice.Objects).ToHashSet();
        var tapCosts = groups.SelectMany(g => g.Abilities).Select(a => a.ExtraCost?.Component)
            .Concat((spend?.ObjectCosts ?? []).Select(e => e.Cost as ICost)).OfType<ITapChoiceCost>().Distinct().ToArray();
        var tapEligible = tapCosts.Select(c => c.EligibleToTap(payer).ToHashSet()).ToArray();
        var readsBoard = groups.Any(g => g.Abilities.Any(a =>
            ManaPaymentState.BaseAbility(a) is ManaAbility { ReadsPaymentState: true }));
        var equivalent = new Dictionary<ICard, object>();
        var interchangeableTaps = new Dictionary<ICard, (string Name, ManaColor Color, ManaDuration Lasts, bool Snow)>();
        foreach (var (source, abilities, requiredUses) in groups)
        {
            if (requiredUses != 0 || abilities.Count != 1 || !source.Supertypes.Contains(CardSupertype.Basic)
                || !abilities[0].TapsAsCost || abilities[0].HasAdditionalCost
                || abilities[0] is ProjectedManaAbility { Bundle.Choices.Count: > 0 }
                || sacrificeEligible.Concat(tapEligible).Any(set => set.Contains(source))) continue;
            if (ProjectedManaAbility.UnitsOf(abilities[0]) is [{ Restriction: null, Rider: null } unit])
                interchangeableTaps.Add(source, (source.Name, unit.Color, unit.Lasts, unit.Snow));
        }

        if (witnessOnly && filters.Length > 0)
        {
            // Offers only need an executable witness. Try a payment funded
            // by a small number of feeders before exploring larger chains.
            depthLimit = cost.MaximumManaPayment + priceLimit + 1;
            Visit(initial);
            if (best != null) return best;
            failed.Clear();
            depthLimit = int.MaxValue;
        }
        Visit(initial);
        return best;

        ManaCounts Count(ManaPool pool) => spend is { } context ? pool.CountsFor(context) : pool.Counts;

        object Equivalence(ICard source)
        {
            if (readsBoard || groupSensitive || source is not Permanent { IsToken: true } token || producers.Contains(source)
                || nominated?.Contains(source) == true
                || token.Abilities.Any() || tapCosts.Any(tap => tap.Requirement.TotalPower != null))
                return source;
            if (equivalent.TryGetValue(source, out var key)) return key;
            var eligibility = string.Concat(sacrificeEligible.Concat(tapEligible).Select(set => set.Contains(token) ? '1' : '0'));
            return equivalent[source] = (source.Name, token.IsTapped, eligibility);
        }

        void Visit(ManaPaymentState state)
        {
            if (best != null && path.Count >= best.Count) return;
            var counts = Count(state.Pool);
            var pays = counts.CanPay(cost);
            if (pays && pending.Values.All(n => n == 0) && state.CanFinish(spend, reservedLife, keepLastLife))
            {
                if (!manual || AllCanHelp()) best = path.ToList();
                return;
            }
            if (path.Count == depthLimit || (best != null && path.Count + 1 >= best.Count)) return;

            var key = ResourceKey(state);
            if (failed.TryGetValue(key, out var seen) && seen <= path.Count || !active.Add(key)) return;
            if (failed.Count < EffectiveSearchBudget) failed[key] = path.Count;
            LastSearchStates++;
            // Find a short witness before exploring ways to build up filter mana.
            // In particular, a ready filter and an Island can pay {U}{U} without
            // trying every subset of the other lands that could also feed it.
            var candidates = groups.SelectMany(group => group.Abilities.Select(ability =>
            {
                var contributes = !pays && cost.HybridResolutions().Any(plain => Helps(plain, counts, ProjectedManaAbility.CountsOf(ability)));
                return (group.Source, Ability: ability, Required: pending[group.Source] > 0, Contributes: contributes);
            })).OrderByDescending(step => step.Required).ThenByDescending(step => step.Contributes)
                .ThenByDescending(step => step.Ability.ExtraCost?.Mana != null).ToList();
            var triedTaps = new HashSet<(string, ManaColor, ManaDuration, bool)>();
            foreach (var (source, ability, stillRequired, contributes) in candidates)
            {
                if (witnessOnly && best != null) break;
                if (state.IsUnavailable(source) || (ability.TapsAsCost && state.Tapped.Contains(source))) continue;
                if (interchangeableTaps.TryGetValue(source, out var tap) && !triedTaps.Add(tap)) continue;
                if (!contributes && !(state.HasPaidResource && ManaPaymentState.HasVariableOutput(ability))
                    && !ProjectedManaAbility.UnitsOf(ability).Any(u => filterSpends.Any(u.CanSpendOn))
                    && (!stillRequired || manual && !cost.HybridResolutions().Any(plain => Helps(plain, Count(opening), ProjectedManaAbility.CountsOf(ability)))))
                    continue;
                foreach (var (step, next) in state.Advance(ability, spend, keepLastLife: keepLastLife,
                             reservedLife: reservedLife, equivalent: Equivalence, demand: cost.MaximumManaPayment))
                {
                    // A neutral conversion must change a resource or the
                    // usable pool. Clamping the count also bounds a loop
                    // that only produces unusable surplus.
                    if (!stillRequired && ResourceKey(next) == key) continue;
                    if (stillRequired) pending[source]--;
                    path.Add(step);
                    Visit(next);
                    path.RemoveAt(path.Count - 1);
                    if (stillRequired) pending[source]++;
                }
            }
            active.Remove(key);
        }

        bool AllCanHelp()
        {
            var available = opening.Units.ToList();
            foreach (var filter in path.OfType<ProjectedManaAbility>())
                if (filter.ActivationPayment is { } paid)
                    foreach (var unit in paid) available.Remove(unit);
            var counts = ManaPool.CountOf(available.Where(u => spend is null || u.CanSpendOn(spend.Value)));
            for (var i = 0; i < path.Count; i++)
            {
                var output = ProjectedManaAbility.UnitsOf(path[i]);
                if (path.Skip(i + 1).OfType<ProjectedManaAbility>().Any(p => p.ActivationPayment?.Any(output.Contains) == true))
                    continue;
                var usable = ManaPool.CountOf(output.Where(u => spend is null || u.CanSpendOn(spend.Value)));
                if (usable.IsEmpty || !cost.HybridResolutions().Any(plain => Helps(plain, counts, usable))) return false;
            }
            return true;
        }

        string ResourceKey(ManaPaymentState state)
        {
            var key = new StringBuilder();
            key.Append(state.HasPaidResource).Append('/').Append(state.Life).Append('/').Append(state.Damage).Append('/').Append(state.Energy).Append(':');
            foreach (var id in state.Tapped.Select(Ordinal).Order()) key.Append(id).Append(',');
            key.Append(':');
            foreach (var id in state.Unavailable.Select(Ordinal).Order()) key.Append(id).Append(',');
            key.Append(':');
            foreach (var id in state.ReservedByOpaqueCost.Select(Ordinal).Order()) key.Append(id).Append(',');
            key.Append(':');
            foreach (var entry in state.CounterChanges.OrderBy(e => Ordinal(e.Key.Item1)).ThenBy(e => e.Key.Item2.Name, StringComparer.Ordinal))
                key.Append(Ordinal(entry.Key.Item1)).Append('/').Append(entry.Key.Item2.Name).Append('/').Append(entry.Value).Append(',');
            key.Append(':');
            foreach (var line in state.UsedThisTurn.OrderBy(line => Ordinal(line.Item1)).ThenBy(line => line.Item2, StringComparer.Ordinal))
                key.Append(Ordinal(line.Item1)).Append('/').Append(line.Item2).Append(',');
            key.Append(':');
            foreach (var group in state.Pool.Units.GroupBy(u => ((int)u.Color, Restriction(u.Restriction), u.Snow))
                         .OrderBy(group => group.Key.Item1).ThenBy(group => group.Key.Item2).ThenBy(group => group.Key.Snow))
                key.Append(group.Key.Item1).Append('/').Append(group.Key.Item2).Append(group.Key.Snow ? "s" : "").Append('/')
                    .Append(Math.Min(reserve, group.Count())).Append(',');
            key.Append(':');
            foreach (var count in pending.Values) key.Append(count).Append(',');
            return key.ToString();
        }

        int Ordinal(ICard source)
        {
            object key = interchangeableTaps.TryGetValue(source, out var tap) ? tap : source;
            if (!ordinals.TryGetValue(key, out var id)) ordinals.Add(key, id = ordinals.Count);
            return id;
        }

        int Restriction(SpendRestriction? restriction)
        {
            if (restriction == null) return 0;
            if (!restrictions.TryGetValue(restriction, out var id)) restrictions.Add(restriction, id = restrictions.Count + 1);
            return id;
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

    internal static bool CouldActivateInSequence(IManaAbility ability)
    {
        if (ManaPaymentState.BaseAbility(ability) is not ManaAbility { ConditionRead.From: not ManaReadFrom.FixedChoice })
            return CouldActivate(ability);
        // A declared condition can become true during payment. Advance tests it
        // for each occurrence. Intrinsic restrictions still apply to the source.
        return !Rules.ActivatedAbilityRestrictions.IsManaAbilityRestricted(ability) && !ability.IsUsedUpThisTurn
            && (!ability.TapsAsCost || ability.Source is Permanent { IsTapped: false }
                && SummoningSicknessTapGate.CanTapForAbility(ability.Source));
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
                && (ability.Source is not Permanent p || ((!ability.TapsAsCost || !p.IsTapped) && p.Zone == Zones.ZoneType.Battlefield));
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
