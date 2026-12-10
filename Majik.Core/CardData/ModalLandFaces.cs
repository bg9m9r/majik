using Majik.Core.Abilities;
using Majik.Core.CardData.MDFCs;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Definitions;

namespace Majik.Core.CardData;

/// <summary>CR 712.8f and 712.9. Bind both land faces of a legacy modal printing to the same permanent.</summary>
internal static class ModalLandFaces
{
    internal static void Bind(ICard built)
    {
        if (built is not Permanent { Owner: { } owner, PrintedDefinition: { Layout: Layout.ModalDfc } print } land
            || print.Faces.Count != 2 || print.Faces.Any(face => !face.Printed.Types.Contains(CardType.Land))) return;

        if (land.MdfcState is null)
        {
            var state = new MdfcState(print.Faces[0].Printed.Name, print.Faces[1].Printed.Name);
            if (land.PrintedName == state.BackFaceName) state.TurnBackFaceUpToEnter();
            land.MdfcState = state;
        }

        var up = land.UpFaceOrdinal;
        var other = 1 - up;
        if (land.HasAbilitiesOnFace(other)) return;

        foreach (var ability in land.AbilitiesOfEveryFace)
            land.MarkAbilityFace(up, ability);

        foreach (var mana in OracleManaBinder.ParseTapManaCosts(print.Faces[other].Printed.OracleText))
            land.AddFaceAbility(other, new ManaAbility(land, owner, mana));
    }
}
