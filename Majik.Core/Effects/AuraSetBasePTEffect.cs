using Majik.Core.Cards;
using Majik.Core.Zones;

namespace Majik.Core.Effects;

/// <summary>
/// CR 613.7b — Layer 7b set-base-P/T effect for Tezzeret's Touch. While the
/// aura is on the battlefield AND attached to an artifact, the enchanted
/// artifact's base power and toughness become the supplied values (5/5).
/// Reads the aura's <see cref="Permanent.AttachedTo"/> slot dynamically and
/// does NOT expire at end of turn. Overrides <see cref="AppliesTo(Permanent)"/>
/// so the effect is selected during the pre-upgrade <c>applicable</c> filter
/// (the artifact is not yet a creature row at that point), mirroring
/// <see cref="ManlandCycleBecomesPTEffect"/>.
/// </summary>
public sealed class AuraSetBasePTEffect : StaticAbilityEffect
{
    private readonly Permanent _aura;

    /// <summary>CR 613.7b — base power the enchanted artifact becomes.</summary>
    public int NewPower { get; }

    /// <summary>CR 613.7b — base toughness the enchanted artifact becomes.</summary>
    public int NewToughness { get; }

    public AuraSetBasePTEffect(Permanent aura, int power, int toughness)
    {
        _aura = aura ?? throw new ArgumentNullException(nameof(aura));
        NewPower = power;
        NewToughness = toughness;
    }

    public override Layer Layer => Layer.PT_SetBase;

    public override Permanent? Source => _aura;

    public override bool IsActive() =>
        _aura.Zone == ZoneType.Battlefield
        && _aura.AttachedTo != null
        && _aura.AttachedTo.Zone == ZoneType.Battlefield;

    public override bool AppliesTo(Creature creature) => AppliesTo((Permanent)creature);

    public override bool AppliesTo(Permanent permanent) =>
        _aura.AttachedTo != null && ReferenceEquals(permanent, _aura.AttachedTo);

    public override void Apply(CreatureCharacteristics chars)
    {
        chars.Power = NewPower;
        chars.Toughness = NewToughness;
    }

    /// <summary>
    /// Sim-only: reconstruct an identical <see cref="AuraSetBasePTEffect"/> bound to
    /// <paramref name="clonedSource"/> (the aura) for the search-sandbox clone.
    /// AppliesTo reads the cloned aura's AttachedTo dynamically (remapped by RelinkReferences).
    /// preserves: NewPower, NewToughness; aura → clonedSource.
    /// </summary>
    internal override ContinuousEffect? CloneForSim(
        Permanent clonedSource,
        System.Func<System.Collections.Generic.IReadOnlyList<Majik.Core.Players.Player>>? clonedPlayers)
        => new AuraSetBasePTEffect(clonedSource, NewPower, NewToughness);
}
