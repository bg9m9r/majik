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
    internal IReadOnlyList<ManaUnit> SpendableUnits =>
        spend is { } context ? Bundle.Units.Where(u => u.CanSpendOn(context)).ToArray() : Bundle.Units;
    public object Source => Ability.Source;
    public Players.Player Controller => Ability.Controller;
    public ManaCost ManaGenerated { get; } = bundle.Output(spend);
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

    internal static IEnumerable<IManaAbility> For(IManaAbility ability, ManaSpendContext? spend, int? selectedOutput = null)
    {
        var original = ManaAbilityActivator.UnitsOf(ability, ability.ManaGenerated);
        // Nonnegative IDs in earlier recordings indexed the full product.
        // Keep that order when reading them; new IDs index color distributions.
        var compact = selectedOutput is not >= 0;
        var index = 0;
        foreach (var bundle in TriggeredMana.Project(ability, compact))
        {
            var output = compact ? ~index : index;
            index++;
            if (selectedOutput != null && selectedOutput != output) continue;
            if (bundle.Choices.Count == 0 && bundle.Units.SequenceEqual(original))
            {
                if (selectedOutput is null && (spend is null || spend.Value.Permits(ability.SpendRestriction)))
                    yield return ability;
            }
            else
            {
                var projected = new ProjectedManaAbility(ability, bundle, spend, output);
                if (!projected.ManaGenerated.IsZero && (selectedOutput == null || projected.ChoiceIndex == selectedOutput))
                    yield return projected;
            }
            if (selectedOutput != null) yield break;
        }
    }
}
