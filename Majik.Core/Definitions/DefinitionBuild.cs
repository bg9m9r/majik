using Majik.Core.Abilities;
using Majik.Core.CardData;
using Majik.Core.CardData.MDFCs;
using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Game;
using Majik.Core.Layers;
using Majik.Core.Players;

namespace Majik.Core.Definitions;

/// <summary>
/// The one path from a <see cref="CardDefinition"/> to a card. The card it makes is wholly
/// the definition's: the printed line 0, a keyword marker for each keyword line and the
/// runtime object each frame makes (<see cref="FrameDef.Materialize"/>), and nothing else.
/// The builder refuses layouts and authored abilities it cannot materialize. A printed
/// transform frame registers its abilities on their face with the paragraph they came from.
/// </summary>
public static class DefinitionBuild
{
    /// <summary>The card for <paramref name="owner"/>, built against the game the owner sits in or, for a
    /// player in none, a game of its own that nothing else sees (as the by-name build of a card is).</summary>
    public static ICard Build(CardDefinition definition, Player owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return Build(definition, new CardBuildContext(owner, null, owner.Game?.Services ?? GameBuilder.BuildDetached().Services));
    }

    public static ICard Build(CardDefinition definition, CardBuildContext context)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(context);

        if (ReferenceEquals(NamedCardFactory.DeclaredDefinitionOf(definition.Name), definition))
            definition = context.Entity?.Print ?? NamedCardFactory.DefinitionOf(definition.Name)!;

        var expectedFaces = definition.Layout switch
        {
            Layout.Normal => 1,
            Layout.Transform or Layout.Flip => 2,
            _ => throw new NotSupportedException($"{definition.Name}: the {definition.Layout} layout has no handler yet."),
        };
        if (definition.Faces.Count != expectedFaces)
            throw new NotSupportedException($"{definition.Name}: {definition.Layout} needs {expectedFaces} printed faces.");

        var printedTransformCreature = PrintedTransformCreatureFaces.CanBuild(definition);
        if (printedTransformCreature) definition = PrintedTransformCreatureFaces.Read(definition);
        if (PrintedSiegeFaces.CanBuild(definition)) definition = PrintedSiegeFaces.Read(definition);
        var printedFlip = definition.Layout == Layout.Flip;
        if (printedFlip) definition = PrintedFlipFaces.Read(definition);
        var front = definition.Faces[0].Printed;
        var card = DeckCardShellBuilder.Shell(front,
            printedTransformCreature ? CardType.Creature : front.Types[0], requireStats: true);
        var owner = context.Owner;
        card.SetOwner(owner);
        card.SetController(owner);

        if (expectedFaces == 2) card.PrintedDefinition = definition;
        if (definition.Layout == Layout.Transform)
        {
            var back = definition.Faces[1].Printed;
            card.MdfcState = new MdfcState(front.Name, back.Name, new BackFaceCharacteristics(
                back.Name, back.Types.Contains(CardType.Creature), back.Power ?? 0, back.Toughness ?? 0,
                back.Types, back.Subtypes, back.Supertypes, colors: [.. back.ToCharacteristics().Colors],
                loyalty: back.Loyalty, oracleText: back.OracleText,
                hasPrintedPowerToughness: back.PrintedPower is not null || back.PrintedToughness is not null || back.Types.Contains(CardType.Creature)));
        }
        var readFaces = printedTransformCreature || printedFlip ? definition.Faces.ToArray() : null;
        for (var i = 0; i < expectedFaces; i++)
        {
            var face = definition.Faces[i];
            var frames = new FrameBuildContext(card, context, i);
            MaterializeFace(definition, face, frames, owner, markers: true);
            if (readFaces is not null)
            {
                // Copies only rebind a legacy activation if its original build produced an ability.
                var bound = face.Abilities.Where(frame => frame is not PrintedTransformCreatureFaces.BinderActivation binder
                    || card.PrintedAbilitiesOnFace(i, binder.SourceParagraph).Any());
                readFaces[i] = new FaceDef(face.Printed, new Seq<AbilityDef>(bound), face.Spell);
            }
        }

        if (readFaces is not null)
        {
            definition = new CardDefinition(definition.Name, definition.Layout, new Seq<FaceDef>(readFaces), definition.DefinitionKey);
            card.PrintedDefinition = definition;
        }
        card.PrintedBuild = definition;
        return card;
    }

    /// <summary>
    /// The one place a face's abilities become runtime objects: for a card being built
    /// (<paramref name="markers"/>: a keyword line is a marker on the card) and for a copy of one
    /// (CR 707.2: the same frames, onto the copy; its keywords are copiable values the layers give it).
    /// </summary>
    internal static void MaterializeFace(
        CardDefinition definition, FaceDef face, FrameBuildContext frames, Player owner, bool markers)
    {
        var card = frames.Card;
        foreach (var ability in face.Abilities)
        {
            frames.SourceParagraph = (ability as FrameDef)?.SourceParagraph;
            switch (ability)
            {
                case AbilityDef.Keyword keyword:
                    // A keyword with a rule of its own (ward, flashback) expands through its family.
                    if (keyword.Value is not null || !KeywordMarkers.IsReadFromMarker(keyword.Name))
                        throw new NotSupportedException(
                            $"{definition.Name}: the keyword {keyword.Name} is more than a marker the rules read; its family brings it.");
                    if (markers) frames.Add(new KeywordAbility(keyword.Name, card, owner));
                    break;
                case AbilityDef.Static:
                    throw new NotSupportedException($"{definition.Name}: a static ability has no frame yet.");
                case FrameDef frame:
                    frame.Materialize(frames);
                    break;
                default:
                    throw new NotSupportedException($"{definition.Name}: {ability.GetType().Name} has no frame.");
            }
        }
    }
}
