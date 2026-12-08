using Majik.Core.Cards;
using Majik.Core.Zones;

namespace Majik.Core.Effects;

/// <summary>
/// CR 613.4b — "enchanted permanent has base power and toughness N/M": a
/// layer 7b effect read off the Aura's <see cref="Permanent.AttachedTo"/>
/// while the Aura is on the battlefield (Tezzeret's Touch, the Cursed Role).
/// It does not expire at end of turn. Overrides
/// <see cref="AppliesTo(Permanent)"/> so a permanent that another effect makes
/// a creature is selected too.
/// </summary>
public sealed class AuraSetBasePTEffect : StaticAbilityEffect
{
    private readonly Permanent _aura;

    /// <summary>CR 613.4b — base power the enchanted permanent becomes.</summary>
    public int NewPower { get; }

    /// <summary>CR 613.4b — base toughness the enchanted permanent becomes.</summary>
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
