using Majik.Core.Cards;
using Majik.Core.Cards.Types;

namespace Majik.Core.Costs;

/// <summary>
/// "Tap N untapped artifacts and/or creatures you control" (Warden of the
/// Inner Sky). An artifact creature counts once; the player chooses
/// (<see cref="ITapChoiceCost"/>).
/// </summary>
public sealed class TapUntappedArtifactsOrCreaturesCost : TapPermanentsCost
{
    public TapUntappedArtifactsOrCreaturesCost(int count = 3) => Requirement = TapRequirement.Exactly(count);

    public int Count => Requirement.Count;

    /// <summary>A choice made ahead of payment.</summary>
    public IReadOnlyList<Permanent>? Targets
    {
        get => Chosen;
        set => ChooseTapped(value?.Take(Count).ToList());
    }

    public override TapRequirement Requirement { get; }

    public override string Description => $"tap {Count} untapped artifacts and/or creatures you control";

    protected override bool Matches(Permanent permanent) =>
        CurrentTypes.HasType(permanent, CardType.Artifact) || permanent.IsEffectivelyCreature();
}
