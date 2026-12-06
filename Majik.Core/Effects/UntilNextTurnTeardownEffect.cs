using Majik.Core.Cards;

namespace Majik.Core.Effects;

/// <summary>
/// CR 611.2b, 514.2 — the duration of a rule or restriction that is not a layered characteristic:
/// "until your next turn" (a player can't cast noncreature spells, can't cast a spell with a name,
/// may cast sorceries as though they had flash). It changes nothing in the layers; it exists so the
/// effect ends the way every "until your next turn" effect does, through
/// <see cref="ContinuousEffect.UntilNextTurnOf"/> and the untap-step sweep, which runs
/// <paramref name="onExpired"/> (the teardown) once.
/// </summary>
public sealed class UntilNextTurnTeardownEffect : ContinuousEffect
{
    private readonly Action _onExpired;

    public UntilNextTurnTeardownEffect(Action onExpired)
    {
        _onExpired = onExpired ?? throw new ArgumentNullException(nameof(onExpired));
    }

    public override Layer Layer => Layer.Abilities;

    public override bool ChangesCharacteristics => false;

    public override bool AppliesTo(Creature creature) => false;

    public override bool AppliesTo(Permanent permanent) => false;

    public override void Apply(CreatureCharacteristics chars) { }

    public override void OnExpired() => _onExpired();
}
