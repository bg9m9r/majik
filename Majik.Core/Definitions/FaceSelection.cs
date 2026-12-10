using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Layers;
using Majik.Core.Zones;

namespace Majik.Core.Definitions;

/// <summary>CR 709, 712, 715. Which ordinals of an immutable definition supply the current object.</summary>
public enum FaceSelection { Front, Back, Both, Neither }

public sealed record SelectedFaces(CardDefinition Definition, FaceSelection Selection) : IDefinitionData
{
    public IEnumerable<int> Ordinals => Selection switch
    {
        FaceSelection.Front => [0], FaceSelection.Back => [1], FaceSelection.Both => [0, 1],
        FaceSelection.Neither => [], _ => throw new ArgumentOutOfRangeException(),
    };

    public IEnumerable<FaceDef> Faces => Ordinals.Select(i => Definition.Faces[i]);

    internal static SelectedFaces? Physical(Card card)
    {
        var print = card.PrintedDefinition;
        if (print is null) return null;
        if (card is Permanent { IsFaceDown: true } || card.IsExiledFaceDown) return new(print, FaceSelection.Neither);
        var selection = card.CastFace?.Selection ?? (print.Layout switch
        {
            Layout.Split when card.Zone == ZoneType.Battlefield && print.Faces[0].Printed.Subtypes.Contains(Majik.Core.Cards.Types.CardSubtype.Room)
                => FaceSelection.Neither,
            Layout.Split => FaceSelection.Both,
            Layout.ModalDfc or Layout.Transform when card.Zone is ZoneType.Battlefield or ZoneType.Stack &&
                (card.BackFaceOf is not null || card.MdfcState?.IsBackFace == true) => FaceSelection.Back,
            _ => FaceSelection.Front,
        });
        return new(print, selection);
    }

    internal static CopySpec? CopyOn(Card card) =>
        card is Permanent { IsFaceDown: false, Zone: ZoneType.Battlefield, ActiveEffects: { } effects } p
            && CopyGifts.Latest(effects, p)?.Def.Parts[0] is LayerPart.Copy copy ? copy.Spec : null;
}
