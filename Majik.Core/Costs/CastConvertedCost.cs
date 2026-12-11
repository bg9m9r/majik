using System.Text.RegularExpressions;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Definitions;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.Costs;

/// <summary>CR 702.162, 712. Cast a transforming card with its back face up for an alternative cost.</summary>
internal sealed record CastConvertedCost(CardDefinition Print, ManaCost AlternativeManaCost) : IFaceCastCost
{
    private static readonly Regex PrintedCost = new(@"^More Than Meets the Eye\s+((?:\{[^}\r\n]+\})+)",
        RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static CastConvertedCost? Of(ICard card)
    {
        if (card is not Permanent { PrintedDefinition: { Layout: Layout.Transform, Faces.Count: 2 } print,
            MdfcState.BackFaceCharacteristics: not null }) return null;
        var text = print.Faces[0].Printed.OracleText;
        if (text is null || PrintedCost.Match(text) is not { Success: true } match) return null;
        if (print.Faces[1].Printed.Types.Any(type => type is CardType.Land or CardType.Instant or CardType.Sorcery))
            return null;
        return new(print, ManaCost.Parse(match.Groups[1].Value));
    }

    public string Description => "More Than Meets the Eye";
    public string FaceName => Print.Faces[1].Printed.Name;
    public bool IsSorcerySpeed => true;
    public bool WithoutPayingManaCost => false;
    public bool CanCastFor(ICard card, Player caster) => Equals(Of(card));
    public SpellFace Face(ICard card) => new SelectedFaces(Print, FaceSelection.Back).AsSpellFace();
    public SpellDefinition Definition(ICard card, Player caster, GameContext ctx) => SpellDefinition.Vanilla(static _ => []);
    public void OnResolved(ICard card, Player caster) { }
}
