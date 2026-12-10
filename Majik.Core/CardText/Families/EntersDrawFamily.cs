using System.Text.RegularExpressions;
using Majik.Core.CardData;

namespace Majik.Core.CardText;

/// <summary>
/// "When this permanent enters, draw a card." on a permanent card with one face (CR 603.6a, 121.1), naming the
/// permanent by its kind or by the card's own name (in full, or up to its comma). The parameter is "1". The line says
/// "this creature", "this artifact", ... or the name by <see cref="LineReading.Self"/>.
/// </summary>
public sealed class EntersDrawFamily() : WholeLineFamily("enters-draw", "CR 603.6a", "CR 121.1")
{
    private static readonly string[] Kinds = ["creature", "artifact", "enchantment", "Aura", "Equipment", "land"];

    private static readonly Regex Shape = new(
        @"^When (this creature|this artifact|this enchantment|this Aura|this Equipment|this land|(?<name>.+)) enters, draw a card\.$",
        RegexOptions.CultureInvariant);

    protected override LineReading? ReadLine(string text, CardEntity? card)
    {
        if (card is null || !LineText.HasOneFace(card) || LineText.IsA(card, "Instant") || LineText.IsA(card, "Sorcery")) return null;
        if (Shape.Match(LineText.Bare(text)) is not { Success: true } m) return null;
        var named = m.Groups["name"];
        if (!named.Success) return new LineReading(Name, "1", m.Groups[1].Value["this ".Length..]);
        return named.Value == card.Name || named.Value == card.Name.Split(',')[0] ? new LineReading(Name, "1", OwnName) : null;
    }

    protected override string? PrintLine(LineReading reading) =>
        reading.Parameters != "1" ? null
        : reading.Self == OwnName ? $"When {OwnName} enters, draw a card."
        : reading.Self is not null && Kinds.Contains(reading.Self) ? $"When this {reading.Self} enters, draw a card."
        : null;

    protected override string? SelfOf(CardEntity? card) => card is null ? null : Kinds.FirstOrDefault(k => LineText.IsA(card, k)) ?? "creature";
}
