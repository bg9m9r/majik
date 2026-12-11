using Majik.Core.Cards;
using Majik.Core.Cards.Types;
using Majik.Core.Definitions;
using Majik.Core.ValueObjects;

namespace Majik.Core.CardData;

/// <summary>Reads each ordinal from its own seed fields (CR 109.3, 202, 204, 205, 208).
/// A legacy card carries its print without gaining executable frames.</summary>
internal static class SeedFaces
{
    public static CardDefinition Read(CardEntity row)
    {
        var authored = NamedCardFactory.DeclaredDefinitionOf(row.Name);
        IReadOnlyList<CardEntityFace> source = row.Faces.Count > 0 ? row.Faces :
            [RowFace(row)];
        if (authored is not null && source.Count != authored.Faces.Count)
            throw new InvalidDataException($"{row.Name}: the definition and seed have different face counts.");
        var frames = source.Count > 1 ? NamedCardFactory.DeclaredFaceFrames(source[0].Name) : default;
        if (frames.Count == 0 && source.Count > 1) frames = NamedCardFactory.DeclaredFaceFrames(row.Name);
        if (frames.Count != 0 && frames.Count != source.Count) throw new InvalidDataException($"{row.Name}: frame ordinals disagree with print.");
        var faces = source.Select((face, ordinal) =>
        {
            var behavior = authored?.Faces[ordinal];
            if (behavior is not null && behavior.Printed.Name != face.Name)
                throw new InvalidDataException($"{row.Name}: face {ordinal} disagrees with the definition.");
            var abilities = behavior?.Abilities ?? (frames.Count == 0 ? default : frames[ordinal]);
            // Rule 702.114. The keyword itself, printed on this face, defines its colour.
            if (source.Count > 1 && face.OracleText?.Split('\n').Any(line => line == "Devoid"
                    || line.StartsWith("Devoid (", StringComparison.Ordinal)) == true
                && !abilities.OfType<Layers.AbilityDef.Keyword>().Any(k => k.Name == "Devoid"))
                abilities = new Seq<Layers.AbilityDef>(abilities.Append(new Layers.AbilityDef.Keyword("Devoid")));
            return new FaceDef(Printed(face), abilities, behavior?.Spell);
        });
        return new CardDefinition(row.Name, Layouts.FromSeed(row.Layout), new Seq<FaceDef>(faces), row.OracleId)
        {
            Meld = row.Meld,
        };
    }

    internal static CardEntityFace RowFace(CardEntity row) =>
        new(row.Name, row.ManaCost, row.TypeLine, row.OracleText, row.Power, row.Toughness, row.Loyalty,
            CardColors.ReadScryfallColorLetters(row.PrintedColorsJson),
            row.ColorIndicator, row.Defense);

    internal static PrintedFace Printed(CardEntityFace face)
    {
        var types = TypeLineParser.Parse(face.TypeLine ?? "");
        // CR 604.3, 105.2 — "[this] is all colors" defines the face's colours in every zone, as a
        // colour indicator does (Awaken the Maelstrom has no mana cost and no indicator).
        var indicator = face.OracleText?.Split('\n').Contains($"{face.Name} is all colors.") == true
            ? ["W", "U", "B", "R", "G"] : face.ColorIndicator;
        return new PrintedFace(face.Name, face.ManaCost ?? "", new Seq<CardType>(types.Types),
            new Seq<CardSubtype>(types.Subtypes), new Seq<CardSupertype>(types.Supertypes),
            int.TryParse(face.Power, out var power) ? power : null,
            int.TryParse(face.Toughness, out var toughness) ? toughness : null, face.Loyalty,
            new Seq<ManaColor>(CardColors.FromScryfallColors(indicator)),
            face.TypeLine, face.Power, face.Toughness, face.Defense,
            face.Colors is null ? null : new Seq<ManaColor>(CardColors.FromScryfallColors(face.Colors)),
            face.OracleText);
    }
}
