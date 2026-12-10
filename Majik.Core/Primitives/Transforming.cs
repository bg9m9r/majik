using Majik.Core.Abilities;
using Majik.Core.Cards;
using Majik.Core.Zones;

namespace Majik.Core.Primitives;

/// <summary>
/// CR 701.27 — "transform": turn a double-faced permanent over. The one
/// place a resolving spell or ability does it, so the rules that make the
/// instruction do nothing are applied once.
/// </summary>
public static class Transforming
{
    /// <summary>Transform <paramref name="permanent"/> for the resolving
    /// spell or ability. False when nothing happens: it is not on the
    /// battlefield, it has one face (CR 701.27c), or the permanent has already
    /// transformed since its own ability went on the stack or its delayed
    /// ability was created (CR 701.27f).</summary>
    public static bool Transform(ResolutionContext rc, Permanent permanent) => Turn(rc, permanent, FaceChangeKind.Transform);

    public static bool Convert(ResolutionContext rc, Permanent permanent) => Turn(rc, permanent, FaceChangeKind.Convert);

    private static bool Turn(ResolutionContext rc, Permanent permanent, FaceChangeKind kind)
    {
        ArgumentNullException.ThrowIfNull(rc);
        ArgumentNullException.ThrowIfNull(permanent);
        if (permanent.Zone != ZoneType.Battlefield || permanent.IsFaceDown) return false;
        if (permanent.MdfcState is not { } faces) return false;
        var print = permanent.PrintedDefinition;
        if (faces.BackFaceCharacteristics is null && print?.Layout is not (Definitions.Layout.Transform or Definitions.Layout.ModalDfc)) return false;
        if (print?.Faces.Count == 2 && print.Faces[faces.IsBackFace ? 0 : 1].Printed.Types
            .Any(t => t is Cards.Types.CardType.Instant or Cards.Types.CardType.Sorcery)) return false;
        if (Keywords.DayboundNightbound.HasDaybound(permanent) || Keywords.DayboundNightbound.HasNightbound(permanent)) return false;
        if (ReferenceEquals(rc.Source, permanent) && rc.SourceObject is { } self && permanent.Ref != self) return false;
        if (ReferenceEquals(rc.Source, permanent)
            && (rc.SourceTransformsWhenActivated ?? rc.SourceTransformsWhenTriggered) is { } then
            && then != faces.TransformCount) return false;
        faces.Turn(kind);
        return true;
    }
}
