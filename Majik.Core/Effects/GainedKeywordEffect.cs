using Majik.Core.Cards;

namespace Majik.Core.Effects;

/// <summary>
/// CR 611.2a, 611.2c — "It gains [keyword]" with no stated duration, from a
/// resolving spell or ability: the effect lasts for as long as the permanent
/// is the object it was given to (CR 400.7), not until end of turn (unearth's
/// haste, CR 702.84a, stays if the creature is still there next turn).
/// </summary>
public sealed class GainedKeywordEffect : ContinuousEffect
{
    private readonly Permanent _target;
    private readonly string _keyword;

    public GainedKeywordEffect(Permanent target, string keyword)
    {
        _target = target ?? throw new ArgumentNullException(nameof(target));
        if (string.IsNullOrWhiteSpace(keyword)) throw new ArgumentException("Keyword required", nameof(keyword));
        _keyword = keyword;
        Tracks(_target);
    }

    public override Layer Layer => Layer.Abilities;
    public override bool AppliesTo(Creature c) => ReferenceEquals(c, _target);
    public override bool AppliesTo(Permanent permanent) => ReferenceEquals(permanent, _target);
    public override void Apply(CreatureCharacteristics chars) => chars.Keywords.Add(_keyword);
    internal override Permanent? SimAnchorPermanent => _target;

    internal override ContinuousEffect? CloneForSim(
        Permanent clonedSource,
        Func<IReadOnlyList<Majik.Core.Players.Player>>? clonedPlayers) =>
        new GainedKeywordEffect(clonedSource, _keyword);
}
