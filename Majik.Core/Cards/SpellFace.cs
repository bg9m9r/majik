using Majik.Core.Cards.Types;

namespace Majik.Core.Cards;

/// <summary>
/// The characteristics a card has as a spell when it is cast as something
/// other than its printed self: one half of a split card (CR 709.3a), both
/// halves fused (CR 709.4d / 702.102c) or an adventurer card's adventure
/// (CR 715.3b). While the card is cast this way, its name, mana cost (and so
/// mana value and colours, CR 105.2 / 202.3), types and subtypes are this
/// face's, and only this face's (<see cref="Card.CastFace"/>).
/// </summary>
public sealed record SpellFace(
    string Name,
    ValueObjects.ManaCost ManaCost,
    IReadOnlyList<CardType> CardTypes,
    IReadOnlyList<CardSubtype> Subtypes,
    Majik.Core.Definitions.FaceSelection Selection = Majik.Core.Definitions.FaceSelection.Front)
{
    /// <summary>The mana cost in brace form ("{1}{U}"), as <see cref="Card.ManaCost"/> reports it.</summary>
    public string ManaCostText { get; } = ManaCost.ToBraceString();

    /// <summary>An instant or sorcery face with no subtypes.</summary>
    public static SpellFace Spell(string name, ValueObjects.ManaCost cost, CardType type) =>
        new(name, cost, new[] { type }, Array.Empty<CardSubtype>());
}
