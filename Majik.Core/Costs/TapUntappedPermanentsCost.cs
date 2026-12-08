using Majik.Core.Cards;

namespace Majik.Core.Costs;

/// <summary>"Tap [N] untapped [noun] you control" as a cost (CR 602.2b).</summary>
public sealed class TapUntappedPermanentsCost : TapPermanentsCost
{
    private readonly PermanentNoun _noun;

    public TapUntappedPermanentsCost(int count, PermanentNoun noun)
    {
        Requirement = TapRequirement.Exactly(count);
        _noun = noun ?? throw new ArgumentNullException(nameof(noun));
    }

    public override TapRequirement Requirement { get; }

    public override string Description => $"tap {Requirement.Count} untapped {_noun.Text} you control";

    protected override bool Matches(Permanent permanent) => _noun.Matches(permanent);
}
