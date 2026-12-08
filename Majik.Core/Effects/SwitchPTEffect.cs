using Majik.Core.Cards;

namespace Majik.Core.Effects;

/// <summary>
/// CR 613.7d — Layer 7d P/T switch. After all other 7-layer effects
/// have computed the working P/T, switch them. Applies last in layer 7
/// per CR 613.7d.
/// </summary>
public sealed class SwitchPTEffect : ContinuousEffect
{
    private readonly Permanent _target;

    public SwitchPTEffect(Permanent target)
    {
        _target = target ?? throw new ArgumentNullException(nameof(target));
        Tracks(_target);
    }

    public override Layer Layer => Layer.PT_Switch;
    // Sim-only: the cloner routes this effect to the cloned _target permanent.
    // Source is intentionally NOT overridden — see BecomesPTEffect for rationale.
    internal override Permanent? SimAnchorPermanent => _target;
    public override bool AppliesTo(Creature c) => ReferenceEquals(c, _target);
    // #4352 — the target may be a land animated into a creature (CR 613.1d).
    public override bool AppliesTo(Permanent permanent) => ReferenceEquals(permanent, _target);
    public override bool IsActive() =>
        _target.Zone == Majik.Core.Zones.ZoneType.Battlefield;

    public override void Apply(CreatureCharacteristics chars)
    {
        (chars.Power, chars.Toughness) = (chars.Toughness, chars.Power);
    }

    /// <summary>
    /// Sim-only: reconstruct an identical <see cref="SwitchPTEffect"/> bound to
    /// <paramref name="clonedSource"/> for the search-sandbox clone.
    /// preserves: nothing beyond the target reference; target → clonedSource (as Creature).
    /// </summary>
    internal override ContinuousEffect? CloneForSim(
        Permanent clonedSource,
        System.Func<System.Collections.Generic.IReadOnlyList<Majik.Core.Players.Player>>? clonedPlayers)
        => clonedSource is Permanent clonedCreature
            ? new SwitchPTEffect(clonedCreature)
            : null;
}
