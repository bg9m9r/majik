using Majik.Core.Cards;
using Majik.Core.Definitions;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.Costs;

/// <summary>
/// CR 712.11a, 118.9 — an effect casts a transforming card with its back face up without paying
/// its mana cost (a defeated Siege, CR 310.11b). It exists only while that effect resolves: no
/// player holds it as a permission.
/// </summary>
internal sealed record CastTransformedCost(CardDefinition Print) : IFaceCastCost
{
    private PrintedFace Back => Print.Faces[1].Printed;
    public string FaceName => Back.Name;
    public string Description => $"Cast {FaceName} without paying its mana cost";
    public ManaCost AlternativeManaCost => ManaCost.Zero;
    public bool WithoutPayingManaCost => true;
    public bool IsSorcerySpeed => false;
    public bool ConditionsHold(ICard card, Player caster) => card is Card c && ReferenceEquals(Print, c.PrintedDefinition);
    public bool CanCastFor(ICard card, Player caster) => false;
    public SpellFace Face(ICard card) => new SelectedFaces(Print, FaceSelection.Back).AsSpellFace();

    /// <summary>The back's spell ability. A permanent spell needs none (CR 608.3). A sorcery
    /// back whose text is unread resolves to nothing: its card is refused in player games, by its
    /// record, until the text is read (#5525).</summary>
    public SpellDefinition Definition(ICard card, Player caster, GameContext ctx) =>
        Print.Faces[1].Spell?.ToSpellDefinition(card, Back) ?? SpellDefinition.Vanilla(static _ => []);

    public void OnResolved(ICard card, Player caster) { }
}
