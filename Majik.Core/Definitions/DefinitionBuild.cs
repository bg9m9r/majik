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
/// A two-faced card is built as its front, with both faces' abilities on their own face; the
/// casting and land paths decide what reaches the other one. A meld card is one printed face,
/// tied to its pair (<see cref="CardDefinition.Meld"/>); the melded result is a card of its
/// own, never a face of either front (CR 712.4). A Saga face, on a card of any layout, is read
/// into its chapters (<see cref="PrintedSagaFaces"/>), and a Class or Case face into its levels or
/// its solve sections (<see cref="PrintedClassAndCaseFaces"/>).
/// </summary>
public static class DefinitionBuild
{
    /// <summary>How many printed faces a card of this layout is built with; null for a layout
    /// the builder has no handler for. Adventure and ModalDfc cards are built with both faces' abilities and are cast as their front
    /// only (#5484, #5485): DefinitionLayoutGuardTests lets no card be authored in them.</summary>
    internal static int? PrintedFaceCount(Layout layout) => layout switch
    {
        Layout.Normal or Layout.Meld or Layout.Saga or Layout.Class or Layout.Case
            or Layout.Leveler or Layout.Prototype => 1,
        Layout.Transform or Layout.Flip or Layout.ModalDfc or Layout.Adventure => 2,
        _ => null,
    };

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

        var expectedFaces = PrintedFaceCount(definition.Layout)
            ?? throw new NotSupportedException($"{definition.Name}: the {definition.Layout} layout has no handler yet.");
        if (definition.Faces.Count != expectedFaces)
            throw new NotSupportedException($"{definition.Name}: {definition.Layout} needs {expectedFaces} printed faces.");
        if (definition.Layout == Layout.Meld ? definition.Meld?.Includes(definition.Name) != true : definition.Meld is not null)
            throw new NotSupportedException(
                $"{definition.Name}: a meld card, and no other, names the meld pair it belongs to.");

        var printedTransformCreature = PrintedTransformCreatureFaces.CanBuild(definition);
        if (printedTransformCreature) definition = PrintedTransformCreatureFaces.Read(definition);
        if (PrintedSiegeFaces.CanBuild(definition)) definition = PrintedSiegeFaces.Read(definition);
        var printedFlip = definition.Layout == Layout.Flip;
        if (printedFlip) definition = PrintedFlipFaces.Read(definition);
        // Last: a Saga face of any layout, and only the lines the readers above left.
        var printedSaga = PrintedSagaFaces.CanRead(definition);
        if (printedSaga) definition = PrintedSagaFaces.Read(definition);
        var printedSections = PrintedClassAndCaseFaces.CanRead(definition);
        if (printedSections) definition = PrintedClassAndCaseFaces.Read(definition);
        var front = definition.Faces[0].Printed;
        var card = DeckCardShellBuilder.Shell(front,
            DeckCardShellBuilder.PickPrimaryType(front.Types) ?? front.Types[0], requireStats: true);
        var owner = context.Owner;
        card.SetOwner(owner);
        card.SetController(owner);
        // CR 702.114a. A card of two faces reads its colour from the selected face (CardColors).
        if (expectedFaces == 1 && definition.Faces[0].Abilities.OfType<AbilityDef.Keyword>().Any(k => k.Name == "Devoid"))
            card.SetDevoid(true);

        if (expectedFaces == 2 || definition.Layout == Layout.Meld) card.PrintedDefinition = definition;
        // Which face is up. A modal card carries no way to cast or play its back from here (#5485).
        if (definition.Layout == Layout.ModalDfc)
            card.MdfcState = new MdfcState(front.Name, definition.Faces[1].Printed.Name);
        if (definition.Layout == Layout.Transform)
        {
            var back = definition.Faces[1].Printed;
            card.MdfcState = new MdfcState(front.Name, back.Name, new BackFaceCharacteristics(
                back.Name, back.Types.Contains(CardType.Creature), back.Power ?? 0, back.Toughness ?? 0,
                back.Types, back.Subtypes, back.Supertypes, colors: [.. back.ToCharacteristics().Colors],
                loyalty: back.Loyalty, oracleText: back.OracleText,
                hasPrintedPowerToughness: back.PrintedPower is not null || back.PrintedToughness is not null || back.Types.Contains(CardType.Creature)));
        }
        var readFaces = printedTransformCreature || printedFlip || printedSaga || printedSections
            ? definition.Faces.ToArray() : null;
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
            definition = new CardDefinition(definition.Name, definition.Layout, new Seq<FaceDef>(readFaces), definition.DefinitionKey)
            {
                Meld = definition.Meld,
            };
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
                    // Devoid is read as the card's colour, not from the marker (CR 702.114, CardColors).
                    if (keyword.Value is not null
                        || keyword.Name != "Devoid" && !KeywordMarkers.IsReadFromMarker(keyword.Name))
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
