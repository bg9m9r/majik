using Majik.Core.Cards;

namespace Majik.Core.Effects;

/// <summary>
/// CR 702.171b — "saddled" is a designation, kept until end of turn or until
/// the permanent leaves the battlefield. It changes no characteristic; read it
/// with <see cref="Keywords.CrewAndSaddle.IsSaddled"/>.
/// </summary>
public sealed class SaddledEffect : ContinuousEffect
{
    private readonly Permanent _target;

    public SaddledEffect(Permanent target)
    {
        _target = target ?? throw new ArgumentNullException(nameof(target));
        Tracks(_target);
    }

    public override Layer Layer => Layer.Abilities;
    public override Permanent? Source => _target;
    public override bool IsActive() => _target.Zone == Majik.Core.Zones.ZoneType.Battlefield;
    public override bool ExpiresAtEndOfTurn => true;
    public override bool AppliesTo(Creature creature) => false;
    public override bool AppliesTo(Permanent permanent) => false;
    public override void Apply(CreatureCharacteristics chars) { }

    internal override ContinuousEffect? CloneForSim(
        Permanent clonedSource,
        System.Func<System.Collections.Generic.IReadOnlyList<Majik.Core.Players.Player>>? clonedPlayers)
        => new SaddledEffect(clonedSource);
}
