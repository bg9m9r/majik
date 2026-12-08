using Majik.Core.Cards;
using Majik.Core.Cards.Types;

namespace Majik.Core.Effects;

/// <summary>
/// CR 613.1f — the layer 6 keyword grant of <see cref="TypeEffects.RegisterLandAnimation"/>.
/// Adds a keyword (Haste) to the animated permanent's effective keyword set so
/// it can attack the turn it is animated.
/// </summary>
public sealed class AnimateLandKeywordEffect : ContinuousEffect
{
    private readonly Permanent _target;
    private readonly string _keyword;
    private readonly bool _expiresAtEndOfTurn;

    public string Keyword => _keyword;

    public AnimateLandKeywordEffect(Permanent target, string keyword, bool expiresAtEndOfTurn = false)
    {
        _target = target ?? throw new ArgumentNullException(nameof(target));
        Tracks(_target);
        _keyword = keyword ?? throw new ArgumentNullException(nameof(keyword));
        _expiresAtEndOfTurn = expiresAtEndOfTurn;
    }

    public override Layer Layer => Layer.Abilities;
    public override Permanent? Source => _target;
    public override bool IsActive() => _target.Zone == Majik.Core.Zones.ZoneType.Battlefield;
    public override bool ExpiresAtEndOfTurn => _expiresAtEndOfTurn;
    public override bool AppliesTo(Creature creature) => AppliesTo((Permanent)creature);
    public override bool AppliesTo(Permanent permanent) => ReferenceEquals(permanent, _target);

    public override void Apply(CreatureCharacteristics chars) => Apply((PermanentCharacteristics)chars);

    public override void Apply(PermanentCharacteristics chars)
    {
        chars.Keywords.Add(_keyword);
    }
}
