using Majik.Core.Cards;
using Majik.Core.Definitions;
using Majik.Core.Game;
using Majik.Core.Players;
using Majik.Core.ValueObjects;

namespace Majik.Core.Costs;

/// <summary>Rule 709.5. A Room spell has the characteristics and mana cost of the chosen door.</summary>
internal sealed record RoomDoorCastCost(CardDefinition Print, int Ordinal) : IFaceCastCost
{
    private PrintedFace Door => Print.Faces[Ordinal].Printed;
    public string FaceName => Door.Name;
    public string Description => $"Cast {FaceName}";
    public ManaCost AlternativeManaCost => WithoutPayingManaCost ? ManaCost.Zero : ManaCost.Parse(Door.ManaCost);
    public bool WithoutPayingManaCost { get; init; }
    public bool IsSorcerySpeed => true;
    public bool ConditionsHold(ICard card, Player caster) => card is Card c && ReferenceEquals(Print, c.PrintedDefinition);
    public bool CanCastFor(ICard card, Player caster) => ConditionsHold(card, caster);
    public SpellFace Face(ICard card) => new(FaceName, ManaCost.Parse(Door.ManaCost), Door.Types, Door.Subtypes,
        Ordinal == 0 ? FaceSelection.Front : FaceSelection.Back);
    public SpellDefinition Definition(ICard card, Player caster, GameContext ctx) =>
        SpellDefinition.Vanilla(static _ => []);
    public void OnResolved(ICard card, Player caster) { }
}
