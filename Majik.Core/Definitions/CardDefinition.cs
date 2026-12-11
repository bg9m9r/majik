using Majik.Core.CardData;
using Majik.Core.Cards;
using Majik.Core.Game;
using Majik.Core.Players;

namespace Majik.Core.Definitions;

/// <summary>
/// A card as data: its name, how its faces are laid out and the faces. One immutable
/// instance for each card, shared by every game; a built card refers to it
/// (<see cref="Cards.Card.Definition"/>) and the game's state holds it by reference. Every
/// record in it compares by value. <see cref="DefinitionBuild.Build"/> is the one path from
/// it to a card.
/// </summary>
public sealed partial record CardDefinition : IDefinitionData, IPrintedCardBuild
{
    public CardDefinition(string name, Layout layout, Seq<FaceDef> faces, string? definitionKey = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (faces.Count == 0) throw new ArgumentException("A card has at least one face.", nameof(faces));
        Name = name;
        Layout = layout;
        Faces = faces;
        DefinitionKey = definitionKey ?? $"definition:{name}";
    }

    ICard IPrintedCardBuild.Build(Player owner, GameServices services) =>
        DefinitionBuild.Build(this, new CardBuildContext(owner, null, services));

    public string Name { get; }

    /// <summary>Identifies a printed record shared across instances. An ordinal indexes Faces in this record.</summary>
    public string DefinitionKey { get; }

    public Layout Layout { get; }

    public Seq<FaceDef> Faces { get; }

    /// <summary>The meld pair this card belongs to, as a front card of it or as the melded result;
    /// null for every other card.</summary>
    public MeldPair? Meld { get; init; }
}
