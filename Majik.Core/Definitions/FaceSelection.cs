using Majik.Core.Cards;
using Majik.Core.Effects;
using Majik.Core.Layers;
using Majik.Core.Zones;

namespace Majik.Core.Definitions;

/// <summary>CR 709, 712, 715. Which ordinals of an immutable definition supply the current object.</summary>
public enum FaceSelection { Front, Back, Both, Neither }

public static class FaceSelections
{
    public static IReadOnlyList<int> Ordinals(this FaceSelection selection) => selection switch
    {
        FaceSelection.Front => [0], FaceSelection.Back => [1], FaceSelection.Both => [0, 1],
        FaceSelection.Neither => [], _ => throw new ArgumentOutOfRangeException(),
    };
}

public sealed record SelectedFaces(CardDefinition Definition, FaceSelection Selection) : IDefinitionData
{
    public IReadOnlyList<int> Ordinals => Selection.Ordinals();

    public IEnumerable<FaceDef> Faces => Ordinals.Select(i => Definition.Faces[i]);

    public bool IsRoom => Definition.Layout == Layout.Split &&
        Definition.Faces[0].Printed.Subtypes.Contains(Cards.Types.CardSubtype.Room);

    public IEnumerable<PrintedFace> Printed => Faces.Select(f => f.Printed);
    public IReadOnlyList<string> Names => ActiveNames.ToList();
    internal ObjectNames ActiveNames => NamesOf(Definition, Selection);

    private static ObjectNames NamesOf(CardDefinition print, FaceSelection selection) => selection switch
    {
        FaceSelection.Front => new(print.Faces[0].Printed.Name),
        FaceSelection.Back => new(print.Faces[1].Printed.Name),
        FaceSelection.Both => new(print.Faces[0].Printed.Name, print.Faces[1].Printed.Name),
        _ => default,
    };
    public bool IsFlip => Definition.Layout == Layout.Flip;
    public IEnumerable<FaceDef> ColorFaces => IsFlip && Selection != FaceSelection.Neither ? [Definition.Faces[0]] : Faces;
    public string Cost => IsFlip && Selection != FaceSelection.Neither ? Definition.Faces[0].Printed.ManaCost
        : Selection == FaceSelection.Both
        ? Game.SplitCardCast.FuseCost(Definition.Faces[0].Printed.ManaCost, Definition.Faces[1].Printed.ManaCost).ToBraceString()
        : Printed.FirstOrDefault()?.ManaCost ?? "";
    public string DisplayCost => Selection == FaceSelection.Both
        ? string.Join(" // ", Printed.Select(p => string.IsNullOrEmpty(p.ManaCost) ? "" : ValueObjects.ManaCost.Parse(p.ManaCost).ToBraceString()))
        : Cost;
    public string ManaValueBasis => Selection == FaceSelection.Back && Definition.Layout is Layout.Transform or Layout.Flip
        ? Definition.Faces[0].Printed.ManaCost : Cost;
    public IEnumerable<PrintedFace> TypeLine => IsRoom ? [Definition.Faces[0].Printed] : Printed;
    internal SpellFace AsSpellFace() => new(ActiveNames.Display, ValueObjects.ManaCost.Parse(Cost),
        TypeLine.SelectMany(p => p.Types).Distinct().ToArray(), TypeLine.SelectMany(p => p.Subtypes).Distinct().ToArray(), Selection);
    public int? Power => Printed.FirstOrDefault()?.Power;
    public int? Toughness => Printed.FirstOrDefault()?.Toughness;
    public (int Power, int Toughness)? Stats => Printed.FirstOrDefault() is { PrintedPower: not null, PrintedToughness: not null } p
        ? (p.Power ?? 0, p.Toughness ?? 0) : null;

    internal SelectedFaces ForReceiver(Permanent receiver) =>
        IsRoom ? this with { Selection = receiver.UnlockedDoors }
        : IsFlip ? this with { Selection = receiver.IsFlipped ? FaceSelection.Back : FaceSelection.Front }
        : this;

    /// <summary>Rule 707.9. Copy exceptions belong to the supplying record, and copy onward.</summary>
    internal SelectedFaces WithExceptions(CopyExceptions except)
    {
        var faces = Definition.Faces.Select(f =>
        {
            var p = f.Printed;
            var v = except.ApplyTo(new CopySpec(p.ToCharacteristics())).Values;
            var changed = p with
            {
                Name = v.Name, ManaCost = v.ManaCost, Power = v.Power, Toughness = v.Toughness,
                Types = new(v.Types.Order()), Subtypes = new(v.Subtypes.Order()), Supertypes = new(v.Supertypes.Order()),
                PrintedPower = except.PowerToughness?.Power.ToString() ?? p.PrintedPower,
                PrintedToughness = except.PowerToughness?.Toughness.ToString() ?? p.PrintedToughness,
                PrintedColors = except.Colors is null ? p.PrintedColors : new(v.Colors.Order()),
                TypeLine = except.AddTypes is null && except.SetTypeLine is null && except.AddSubtypes is null && except.RemoveSupertypes is null
                    ? p.TypeLine : TypeWords(v),
            };
            return new FaceDef(changed, f.Abilities, f.Spell);
        });
        return new(new CardDefinition(Definition.Name, Definition.Layout, new(faces), Definition.DefinitionKey)
            { Meld = Definition.Meld }, Selection);
    }

    internal static string TypeWords(ObjectCharacteristics v)
    {
        var main = string.Join(" ", v.Supertypes.Order().Select(t => t.ToString()).Concat(v.Types.Order().Select(t => t.ToString())));
        return v.Subtypes.Count == 0 ? main : $"{main} — {string.Join(" ", v.Subtypes.Order())}";
    }

    internal static SelectedFaces? Multi(Card card) => card.PrintedDefinition?.Faces.Count > 1 ? Physical(card) : null;

    internal static SelectedFaces? Physical(Card card, bool inspectingConcealedPrint = false)
    {
        if (card.PrintedDefinition is not { } print) return null;
        return PhysicalSelection(card, print, inspectingConcealedPrint) is { } selection ? new(print, selection) : null;
    }

    // A reversible printing can have a joined data label and a single rules face.
    // Use the same selection for names without allocating a SelectedFaces object.
    internal static ObjectNames? PhysicalNames(Card card)
    {
        if (card.PrintedDefinition is not { } print) return null;
        return PhysicalSelection(card, print, inspectingConcealedPrint: false) is { } selection ? NamesOf(print, selection) : null;
    }

    private static FaceSelection? PhysicalSelection(Card card, CardDefinition print, bool inspectingConcealedPrint)
    {
        if (!inspectingConcealedPrint && (card is Permanent { IsFaceDown: true } || card.IsExiledFaceDown)) return FaceSelection.Neither;
        var selection = card.CastFace?.Selection ?? (print.Layout switch
        {
            Layout.Split when card.Zone == ZoneType.Battlefield && print.Faces[0].Printed.Subtypes.Contains(Majik.Core.Cards.Types.CardSubtype.Room)
                => card is Permanent room ? room.UnlockedDoors : FaceSelection.Neither,
            Layout.Split => FaceSelection.Both,
            Layout.Flip when card is Permanent { IsFlipped: true } => FaceSelection.Back,
            Layout.ModalDfc or Layout.Transform when card.MdfcState?.IsBackFace == true => FaceSelection.Back,
            _ => FaceSelection.Front,
        });
        return selection is FaceSelection.Back or FaceSelection.Both && print.Faces.Count < 2
            ? null : selection;
    }

    internal static CopySpec? CopyOn(Card card) =>
        card is Permanent { IsFaceDown: false, Zone: ZoneType.Battlefield, ActiveEffects: { } effects } p
            && CopyGifts.Latest(effects, p)?.Def.Parts[0] is LayerPart.Copy copy ? copy.Spec : null;
}
