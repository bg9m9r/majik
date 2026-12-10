using System.Text.Json.Serialization;

namespace Majik.Core.CardData;

/// <summary>
/// One face of a multi-faced card (CR 709 split, 710 flip, 712 double-faced,
/// 715 adventurer), as the card data prints it. Its ordinal is its position on the printing.
/// </summary>
public sealed record CardEntityFace(
    string Name,
    string? ManaCost = null,
    string? TypeLine = null,
    string? OracleText = null,
    string? Power = null,
    string? Toughness = null,
    int? Loyalty = null,
    IReadOnlyList<string>? Colors = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<string>? ColorIndicator = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    int? Defense = null);
