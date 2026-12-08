using Majik.Core.Cards;

namespace Majik.Core.Effects;

/// <summary>
/// CR 613.1d / 613.6 Layer 6 — strips a single named keyword from a fixed
/// creature for "until your next turn" (NOT end of turn). The generic,
/// duration-gated sibling of <see cref="LoseKeywordUntilEndOfTurnEffect"/>:
/// where that effect is dropped by CR 514.2 cleanup, this one stays live until
/// the external <paramref name="isActive"/> predicate returns false (the
/// creating card flips its backing flag on the controller's next turn-start).
/// The keyword set under <see cref="CreatureCharacteristics.Keywords"/> is
/// ordinal-ignore-case, so casing of <paramref name="keyword"/> is irrelevant.
/// </summary>
public sealed class UntilControllerNextTurnLoseKeywordEffect : ContinuousEffect
{
    private readonly Permanent _target;
    private readonly string _kw;
    private readonly Func<bool> _isActive;

    public UntilControllerNextTurnLoseKeywordEffect(
        Permanent target, string keyword, Func<bool> isActive)
    {
        _target = target ?? throw new ArgumentNullException(nameof(target));
        Tracks(_target);
        if (string.IsNullOrWhiteSpace(keyword))
            throw new ArgumentException("Keyword required", nameof(keyword));
        _kw = keyword;
        _isActive = isActive ?? throw new ArgumentNullException(nameof(isActive));
    }

    public override Layer Layer => Layer.Abilities;

    public override bool ExpiresAtEndOfTurn => false;

    public override bool IsActive() => _isActive();

    internal override Permanent? SimAnchorPermanent => _target;

    public override bool AppliesTo(Creature c) => ReferenceEquals(c, _target);
    // #4352 — the target may be a land animated into a creature (CR 613.1d).
    public override bool AppliesTo(Permanent permanent) => ReferenceEquals(permanent, _target);

    public override void Apply(CreatureCharacteristics chars)
    {
        chars.Keywords.Remove(_kw);
    }
}
