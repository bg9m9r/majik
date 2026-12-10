using Majik.Core.Abilities;
using Majik.Core.CardData;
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
/// It fails closed: a layout it has no handler for, a keyword that is more than a marker, a
/// static ability and an ability with no frame are refused with the reason, never built
/// partly (a later slice brings each with its game).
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

        if (definition.Layout != Layout.Normal)
            throw new NotSupportedException(
                $"{definition.Name}: the {definition.Layout} layout has no handler yet; only Normal is built.");
        if (definition.Faces.Count != 1)
            throw new NotSupportedException($"{definition.Name}: a normal card has one face, this has {definition.Faces.Count}.");

        var face = definition.Faces[0];
        var card = Shell(face.Printed);
        var owner = context.Owner;
        card.SetOwner(owner);
        card.SetController(owner);
        if (card is Card concrete)
        {
            foreach (var type in face.Printed.Types.Skip(1)) concrete.AddCardType(type);
            if (face.Printed.ColorIndicator.Count > 0) concrete.SetColorIndicator([.. face.Printed.ColorIndicator]);
        }

        MaterializeFace(definition, face, new FrameBuildContext(card, context), owner, markers: true);

        ((Card)card).PrintedBuild = definition;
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
            switch (ability)
            {
                case AbilityDef.Keyword keyword:
                    // A keyword with a rule of its own (ward, flashback) expands through its family.
                    if (keyword.Value is not null || !KeywordMarkers.IsReadFromMarker(keyword.Name))
                        throw new NotSupportedException(
                            $"{definition.Name}: the keyword {keyword.Name} is more than a marker the rules read; its family brings it.");
                    if (markers) card.AddAbility(new KeywordAbility(keyword.Name, card, owner));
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

    private static ICard Shell(PrintedFace printed)
    {
        var supertypes = printed.Supertypes.ToArray();
        var subtypes = printed.Subtypes.ToArray();
        return printed.Types[0] switch
        {
            CardType.Instant => new Instant(printed.Name, printed.ManaCost, supertypes, subtypes),
            CardType.Sorcery => new Sorcery(printed.Name, printed.ManaCost, supertypes, subtypes),
            CardType.Creature => new Creature(
                printed.Name, printed.ManaCost,
                printed.Power ?? throw Missing(printed, "power"), printed.Toughness ?? throw Missing(printed, "toughness"),
                supertypes, subtypes),
            CardType.Artifact => Vehicle(new Artifact(printed.Name, printed.ManaCost, supertypes, subtypes), printed),
            CardType.Enchantment => new Enchantment(printed.Name, printed.ManaCost, supertypes, subtypes),
            CardType.Land => new Land(printed.Name, supertypes, subtypes),
            CardType.Planeswalker => new Planeswalker(
                printed.Name, printed.ManaCost, printed.Loyalty ?? throw Missing(printed, "loyalty"), supertypes, subtypes),
            var other => throw new NotSupportedException($"{printed.Name}: a card of type {other} is not built yet."),
        };
    }

    // CR 301.7a — a Vehicle prints power and toughness it has only as a creature.
    private static Artifact Vehicle(Artifact artifact, PrintedFace printed)
    {
        if (printed.Power is { } power && printed.Toughness is { } toughness) artifact.SetPrintedPowerToughness(power, toughness);
        return artifact;
    }

    private static ArgumentException Missing(PrintedFace printed, string stat) =>
        new($"{printed.Name}: a {printed.Types[0]} prints a {stat}.");
}
