using Majik.Core.Cards;
using Majik.Core.Cards.Types;

namespace Majik.Core.Costs;

/// <summary>
/// "Tap N untapped Elves you control" (Heritage Druid). The source itself may be one
/// of them; the player chooses (<see cref="ITapChoiceCost"/>).
/// </summary>
public sealed class TapElvesYouControlCost : TapPermanentsCost
{
    public TapElvesYouControlCost(int count = 3) => Requirement = TapRequirement.Exactly(count);

    public int Count => Requirement.Count;

    /// <summary>A choice made ahead of payment.</summary>
    public IReadOnlyList<Creature>? Targets
    {
        get => Chosen?.OfType<Creature>().ToList();
        set => ChooseTapped(value?.Take(Count).ToList<Permanent>());
    }

    public override TapRequirement Requirement { get; }

    public override string Description => $"tap {Count} untapped Elves you control";

    protected override bool Matches(Permanent permanent) =>
        permanent.IsEffectivelyCreature() && permanent.HasSubtype(CardSubtype.Elf);
}
