using Majik.Core.Abilities;
using Majik.Core.Services;
using Majik.Core.ValueObjects;

namespace Majik.Core.Mana;

/// <summary>One alternative during payment search. The usable total is
/// read under the proposed spend. Execution still uses the original ability
/// and the projected units keep their own sources and restrictions.</summary>
internal sealed class ProjectedManaAbility(IManaAbility ability, ManaBundle bundle, ManaSpendContext? spend, int index)
    : IManaAbility
{
    internal IManaAbility Ability { get; } = ability;
    internal ManaBundle Bundle { get; } = bundle;
    internal int? ChoiceIndex { get; } = bundle.Choices.Count == 0 ? null : index;
    private bool Restricted { get; } = bundle.Units.Any(u => u.Restriction != null);
    internal IReadOnlyList<ManaUnit>? ActivationPayment { get; private init; }
    internal IReadOnlyList<Cards.ICard>? CostObjects { get; private init; }

    internal static IManaAbility WithCostObjects(IManaAbility ability, IReadOnlyList<Cards.ICard> objects)
    {
        var projection = ability as ProjectedManaAbility;
        return new ProjectedManaAbility(projection?.Ability ?? ability,
            projection?.Bundle ?? new ManaBundle(UnitsOf(ability), []), null, projection?.ChoiceIndex ?? 0)
        { ActivationPayment = projection?.ActivationPayment, CostObjects = objects };
    }

    internal static bool IsUnrestricted(IManaAbility output) =>
        output is ProjectedManaAbility projected ? !projected.Restricted : output.SpendRestriction == null;

    internal static IManaAbility ForSpend(IManaAbility output, ManaSpendContext spend)
    {
        if (output is ProjectedManaAbility projected)
            return projected.Restricted ? new ProjectedManaAbility(projected.Ability, projected.Bundle, spend, projected.ChoiceIndex ?? 0) : projected;
        return spend.Permits(output.SpendRestriction) ? output
            : new ProjectedManaAbility(output, new ManaBundle(UnitsOf(output), []), spend, 0);
    }

    internal static IManaAbility Funded(IManaAbility ability, IReadOnlyList<ManaUnit> paid)
    {
        var projection = ability as ProjectedManaAbility;
        return new ProjectedManaAbility(projection?.Ability ?? ability,
            projection?.Bundle ?? new ManaBundle(UnitsOf(ability), []), null, projection?.ChoiceIndex ?? 0)
        { ActivationPayment = paid, CostObjects = projection?.CostObjects };
    }

    public object Source => Ability.Source;
    public Players.Player Controller => Ability.Controller;
    public ManaCost ManaGenerated { get; } = bundle.Output(spend);
    private ManaCounts? _counts;

    /// <summary>The mana <paramref name="ability"/> offers the payment search,
    /// with which of it is snow mana (CR 107.4h).</summary>
    internal static ManaCounts CountsOf(IManaAbility ability) => ability is ProjectedManaAbility projected
        ? projected._counts ??= projected.Bundle.Counts(projected.Spend)
        : ManaCounts.Of(ability.ManaGenerated, ManaUnit.IsSnowSource(ability));
    private ManaSpendContext? Spend => spend;
    public bool TapsAsCost => Ability.TapsAsCost;
    public bool HasAdditionalCost => Ability.HasAdditionalCost;
    public bool CostSacrificesOrDiscards => Ability.CostSacrificesOrDiscards;
    public bool CostSacrificesOnlyItsSource => Ability.CostSacrificesOnlyItsSource;
    public ManaAbilityCost? ExtraCost => Ability.ExtraCost;
    public bool CostOnlyTaps => Ability.CostOnlyTaps;
    public bool IsUsedUpThisTurn => Ability.IsUsedUpThisTurn;
    public ManaRider? Rider => Ability.Rider;
    public bool CanActivate() => Ability.CanActivate();
    public ManaCost Activate() => throw new InvalidOperationException("A mana projection cannot be activated.");

    internal static IReadOnlyList<ManaUnit> UnitsOf(IManaAbility ability) => ability is ProjectedManaAbility projected
        ? projected.Bundle.Units : ManaAbilityActivator.UnitsOf(ability, ability.ManaGenerated);

    // Project the same replacement and triggered outcomes, using the amount this
    // occurrence will actually produce. Keep the original ability for live execution.
    internal static IEnumerable<IManaAbility> WithProduction(IManaAbility option, ManaCost amount,
        ManaSpendContext? spend, int demand)
    {
        var previous = option as ProjectedManaAbility;
        var ability = previous?.Ability ?? option;
        int? selected = previous?.ChoiceIndex;
        var compact = selected is not >= 0;
        var index = 0;
        foreach (var bundle in TriggeredMana.Project(ability, compact, demand, amount))
        {
            var choice = compact ? ~index : index;
            index++;
            if (selected == null || selected == choice)
                yield return new ProjectedManaAbility(ability, bundle, spend, choice);
        }
    }

    internal static IEnumerable<IManaAbility> For(IManaAbility ability, ManaSpendContext? spend, int? selectedOutput = null, bool includeFeeders = false, int demand = 1)
    {
        var original = ManaAbilityActivator.UnitsOf(ability, ability.ManaGenerated);
        // Nonnegative IDs in earlier recordings indexed the full product.
        // Keep that order when reading them; new IDs index color distributions.
        var compact = selectedOutput is not >= 0;
        var index = 0;
        foreach (var bundle in TriggeredMana.Project(ability, compact, demand))
        {
            var output = compact ? ~index : index;
            index++;
            if (selectedOutput != null && selectedOutput != output) continue;
            if (bundle.Choices.Count == 0 && bundle.Units.SequenceEqual(original))
            {
                if (selectedOutput is null && (spend is null || spend.Value.Permits(ability.SpendRestriction)))
                    yield return ability;
                else if (includeFeeders && selectedOutput is null)
                    yield return new ProjectedManaAbility(ability, bundle, spend, output);
            }
            else
            {
                var projected = new ProjectedManaAbility(ability, bundle, spend, output);
                if ((includeFeeders || !projected.ManaGenerated.IsZero) && (selectedOutput == null || projected.ChoiceIndex == selectedOutput))
                    yield return projected;
            }
            if (selectedOutput != null) yield break;
        }
    }
}
