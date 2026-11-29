using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.ValueObjects;
using Majik.Core.Zones;

namespace Majik.Core.Costs;

/// <summary>
/// CR 709.3 — cast the right half of a split card, or (CR 702.102) both
/// halves fused. The left half is the card's own printed spell and is cast
/// without this cost. The mana cost is the half's (or, fused, the total of
/// both halves', CR 702.102c), and the definition is the half's stage-2
/// definition, resolved through <see cref="SplitCards.HalfReference"/>.
/// </summary>
public sealed class SplitCardCastCost : IFaceCastCost
{
    public SplitCardSpec Spec { get; }

    /// <summary>True for a fused cast of both halves; false for the right half.</summary>
    public bool Fused { get; }

    public SplitCardCastCost(SplitCardSpec spec, bool fused)
    {
        Spec = spec ?? throw new ArgumentNullException(nameof(spec));
        Fused = fused;
    }

    public string FaceName => Fused ? Spec.Name : Spec.Right.Name;

    public string Description => Fused ? $"Fuse {Spec.FusedCost}" : $"Cast {Spec.Right.Name}";

    public ManaCost AlternativeManaCost => Fused ? Spec.FusedCost : Spec.Right.Cost;

    // A split card's halves share a type in every card the engine has; a
    // fused cast is a sorcery-speed cast when either half is a sorcery.
    public bool IsSorcerySpeed => Spec.Right.IsSorcery || (Fused && Spec.Left.IsSorcery);

    public bool CanCastFor(ICard card, Player caster) =>
        card is not null && caster is not null
        && Spec.Is(card)
        // CR 702.102a — fuse: only from the hand. A right half is cast from
        // the hand here (other zones' permissions use their own costs).
        && card.Zone == ZoneType.Hand
        && ReferenceEquals(card.Owner, caster);

    /// <inheritdoc/>
    public SpellFace? Face(ICard card) => Fused ? Spec.FusedFace : Spec.Right.Face;

    public SpellDefinition? Definition(ICard card, Player caster, GameContext ctx)
    {
        if (ctx.SpellDefinitions is not { } definitions) return null;
        var right = definitions(SplitCards.HalfReference(card, SplitCardCast.Half.Right), caster);
        if (!Fused || right is null) return right;
        var left = definitions(SplitCards.HalfReference(card, SplitCardCast.Half.Left), caster);
        if (left is null) return null;
        // CR 702.102d — a fused spell does everything both halves do, left first.
        return SplitCardCast.BuildFusedDefinition(left, right, Spec.Left.Name, Spec.Right.Name);
    }

    public void OnResolved(ICard card, Player caster)
    {
        // CR 709.3 / 608.2n — the card goes to its owner's graveyard as usual.
    }
}
