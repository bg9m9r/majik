using Majik.Core.Cards;
using Majik.Core.Players;

namespace Majik.Core.Effects;

/// <summary>
/// CR 514.2 — Layer 6 keyword grant whose duration is "until
/// <see cref="ExpiryController"/>'s next turn". Controller-keyed sibling of
/// <see cref="GrantKeywordUntilEndOfTurnEffect"/>. Grants one or more named
/// keywords (e.g. vigilance + reach) to a fixed creature; drops at the
/// controller's next untap step.
///
/// <para>Vehicle: Vivien, Champion of the Wilds' "+1: Until your next turn, up
/// to one target creature gains vigilance and reach".</para>
/// </summary>
public sealed class GrantKeywordsUntilControllersNextTurnEffect : ContinuousEffect
{
    private readonly Permanent _target;
    private readonly string[] _keywords;
    private readonly Player _controller;

    public GrantKeywordsUntilControllersNextTurnEffect(
        Permanent target, Player controller, params string[] keywords)
    {
        _target = target ?? throw new System.ArgumentNullException(nameof(target));
        Tracks(_target);
        _controller = controller ?? throw new System.ArgumentNullException(nameof(controller));
        if (keywords == null || keywords.Length == 0)
            throw new System.ArgumentException("At least one keyword required", nameof(keywords));
        _keywords = keywords;
    }

    public override Layer Layer => Layer.Abilities;

    public override bool ExpiresAtControllersNextTurn => true;
    public override Player? ExpiryController => _controller;

    public override bool AppliesTo(Creature c) => ReferenceEquals(c, _target);
    // #4352 — the target may be a land animated into a creature (CR 613.1d).
    public override bool AppliesTo(Permanent permanent) => ReferenceEquals(permanent, _target);

    public override void Apply(CreatureCharacteristics chars)
    {
        foreach (var kw in _keywords) chars.Keywords.Add(kw);
    }
}
