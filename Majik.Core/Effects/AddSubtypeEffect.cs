using Majik.Core.Cards;
using Majik.Core.Cards.Types;

namespace Majik.Core.Effects;

/// <summary>
/// CR 613.1d — Layer 4 type/subtype-adding effect (Conspiracy, Arcane
/// Adaptation, Xenograft). While active, the target creature gains
/// <see cref="Subtype"/> in addition to its printed subtypes. Doesn't
/// remove existing subtypes.
/// </summary>
public sealed class AddSubtypeEffect : ContinuousEffect
{
    private readonly Permanent _target;
    public CardSubtype Subtype { get; }

    public AddSubtypeEffect(Permanent target, CardSubtype subtype, ObjectTracking tracking = ObjectTracking.ThisObject)
    {
        _target = target ?? throw new ArgumentNullException(nameof(target));
        Tracks(_target, tracking);
        Subtype = subtype;
    }

    /// <summary>The effect ends at cleanup (CR 514.2): "becomes a Dinosaur …
    /// until end of turn".</summary>
    public bool UntilEndOfTurn { get; init; }

    public override bool ExpiresAtEndOfTurn => UntilEndOfTurn;

    public override Layer Layer => Layer.Type;
    public override bool AppliesTo(Creature c) => ReferenceEquals(c, _target);
    // #4352 — the target may be a land animated into a creature (CR 613.1d).
    public override bool AppliesTo(Permanent permanent) => ReferenceEquals(permanent, _target);
    public override bool IsActive() =>
        _target.Zone == Majik.Core.Zones.ZoneType.Battlefield;

    public override void Apply(CreatureCharacteristics chars)
    {
        chars.Subtypes.Add(Subtype);
    }
}
