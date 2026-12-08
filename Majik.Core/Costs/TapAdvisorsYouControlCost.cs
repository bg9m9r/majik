using Majik.Core.Cards;
using Majik.Core.Cards.Types;

namespace Majik.Core.Costs;

/// <summary>
/// "Tap N untapped Advisors you control" (Persistent Petitioners). The source itself may be one
/// of them; the player chooses (<see cref="ITapChoiceCost"/>).
/// </summary>
public sealed class TapAdvisorsYouControlCost : TapPermanentsCost
{
    public TapAdvisorsYouControlCost(int count = 4) => Requirement = TapRequirement.Exactly(count);

    public int Count => Requirement.Count;

    /// <summary>A choice made ahead of payment.</summary>
    public IReadOnlyList<Creature>? Targets
    {
        get => Chosen?.OfType<Creature>().ToList();
        set => ChooseTapped(value?.Take(Count).ToList<Permanent>());
    }

    public override TapRequirement Requirement { get; }

    public override string Description => $"tap {Count} untapped Advisors you control";

    protected override bool Matches(Permanent permanent) =>
        permanent.IsEffectivelyCreature() && permanent.HasSubtype(CardSubtype.Advisor);
}
