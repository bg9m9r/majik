using Majik.Core.Cards;
using Majik.Core.Cards.Types;

namespace Majik.Core.CardData;

/// <summary>
/// Single source of truth for materializing a typed, owner-less
/// <see cref="ICard"/> SHELL from a <see cref="CardEntity"/> seed row —
/// the shape every deck-loading path needs BEFORE the binder/factory chain
/// (run later by <see cref="Majik.Core.Api.GameFacade.Create"/>) attaches
/// abilities. Used by the production deck loader (<c>RealDeckLoader</c>) and
/// by the bot/audit test materializers so they cannot drift apart.
///
/// <para><b>CR 205.1b — a card can have more than one card type.</b> The
/// concrete <see cref="Card"/> subclasses (<see cref="Land"/>,
/// <see cref="Creature"/>, …) each register only their OWN single type, so a
/// dual-type printed card (artifact land, enchantment land, artifact
/// creature) would silently lose its secondary type if we only
/// constructed the primary shell. We pick a primary type for the concrete
/// subclass, then additively flag every OTHER parsed type via
/// <see cref="Card.AddCardType"/>. Without this, Darksteel Citadel /
/// Urza's Saga / Esper Sentinel were NOT artifacts/enchantments in real
/// games, breaking every artifact-matters / enchantment-matters interaction
/// (Affinity, Mox Opal metalcraft, Cranial Plating, Stoneforge, the card's
/// own "artifact" identity).</para>
/// </summary>
public static class DeckCardShellBuilder
{
    /// <summary>
    /// Build the typed shell for <paramref name="entity"/>, preserving ALL
    /// printed card types (CR 205.1b) and stamping the printed color
    /// indicator (CR 202.2c). Does NOT set an owner — callers assign
    /// ownership at game start — and does NOT bind abilities; that happens in
    /// the GameFacade binder/factory chain.
    /// </summary>
    public static ICard Build(CardEntity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);

        var print = entity.Print;
        // The combined shell name remains the legacy factory's lookup key. Its physical
        // definition already has the individual faces, including on a replacement object.
        var row = entity.Faces.Count == 0 ? print.Faces[0].Printed : SeedFaces.Printed(SeedFaces.RowFace(entity));
        if (print.Layout == Majik.Core.Definitions.Layout.Flip)
            row = print.Faces[0].Printed;
        else if (print.Faces.Count > 1 && print.Layout != Majik.Core.Definitions.Layout.Split)
            row = print.Faces[0].Printed with { Name = entity.Name };
        var card = Shell(row, PickPrimaryType(row.Types), requireStats: false);
        card.PrintedDefinition = print;
        PrintedCharacteristics.ApplyColours(card, entity);
        return card;
    }

    internal static Card Shell(Majik.Core.Definitions.PrintedFace face, CardType? primary, bool requireStats)
    {
        // A symbol ("*") is a printed value; an ability of the face defines the number (CR 208.2).
        int Stat(int? value, string field, string? symbol = null) => value ?? (requireStats && symbol is null
            ? throw new ArgumentException($"{face.Name}: a {primary} prints a {field}.") : 0);
        Card card = primary switch
        {
            CardType.Creature => new Creature(face.Name, face.ManaCost, Stat(face.Power, "power", face.PrintedPower),
                Stat(face.Toughness, "toughness", face.PrintedToughness), face.Supertypes, face.Subtypes),
            CardType.Land => new Land(face.Name, face.Supertypes, face.Subtypes),
            CardType.Instant => new Instant(face.Name, face.ManaCost, face.Supertypes, face.Subtypes),
            CardType.Battle => new Battle(face.Name, face.ManaCost, Stat(face.Defense, "defense"),
                face.Supertypes, face.Subtypes),
            CardType.Sorcery => new Sorcery(face.Name, face.ManaCost, face.Supertypes, face.Subtypes),
            CardType.Enchantment => new Enchantment(face.Name, face.ManaCost, face.Supertypes, face.Subtypes),
            CardType.Artifact => new Artifact(face.Name, face.ManaCost, face.Supertypes, face.Subtypes),
            CardType.Planeswalker => new Planeswalker(face.Name, face.ManaCost, Stat(face.Loyalty, "loyalty"),
                face.Supertypes, face.Subtypes),
            _ when requireStats => throw new NotSupportedException($"{face.Name}: a card of type {primary} is not built yet."),
            _ => new Card(face.Name, face.ManaCost, face.Types, face.Supertypes, face.Subtypes),
        };
        foreach (var type in face.Types) card.AddCardType(type);
        if (card is Permanent body && primary != CardType.Creature && (face.Power.HasValue || face.Toughness.HasValue))
            body.SetPrintedPowerToughness(face.Power ?? 0, face.Toughness ?? 0);
        // CR 604.3 — colours its text defines, none among them, replace those of its cost and indicator.
        if (face.DefinedColors is { } defined)
        {
            card.SetDevoid(defined.Count == 0);
            card.SetColorIndicator([.. defined]);
        }
        else if (face.ColorIndicator.Count > 0) card.SetColorIndicator([.. face.ColorIndicator]);
        return card;
    }

    internal static CardType? PickPrimaryType(IReadOnlyList<CardType> types)
    {
        foreach (var p in new[]
        {
            CardType.Creature, CardType.Land, CardType.Instant, CardType.Sorcery,
            CardType.Enchantment, CardType.Artifact, CardType.Planeswalker, CardType.Battle,
        })
        {
            if (types.Contains(p)) return p;
        }
        return null;
    }
}
