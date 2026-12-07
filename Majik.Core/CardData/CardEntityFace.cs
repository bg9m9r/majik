namespace Majik.Core.CardData;

/// <summary>
/// One face of a multi-faced card (CR 709 split, 710 flip, 712 double-faced,
/// 715 adventurer), as the card data prints it. Data only: the game builds its
/// faces from the card's factory, and the joined fields on
/// <see cref="CardEntity"/> are what the binders read.
/// </summary>
public sealed record CardEntityFace(
    string Name,
    string? ManaCost = null,
    string? TypeLine = null,
    string? OracleText = null,
    string? Power = null,
    string? Toughness = null,
    int? Loyalty = null,
    IReadOnlyList<string>? Colors = null);
