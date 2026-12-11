using System.Text.RegularExpressions;
using Majik.Core.CardData;

namespace Majik.Core.CardText;

/// <summary>
/// "When this permanent enters, draw a card." on a permanent card with one face (CR 603.6a, 121.1), naming the
/// permanent by its kind or by the card's own name (in full, or up to its comma): both are the card's own mark
/// (<see cref="SelfReference.Normalise"/>). The parameter is "1".
/// </summary>
public sealed class EntersDrawFamily() : WholeLineFamily("enters-draw", "CR 603.6a", "CR 121.1")
{
    private static readonly Regex Shape = new(@"^When ~ enters, draw a card\.$", RegexOptions.CultureInvariant);

    protected override LineReading? ReadLine(string text, CardEntity? card)
    {
        if (card is null || !LineText.HasOneFace(card) || LineText.IsA(card, "Instant") || LineText.IsA(card, "Sorcery")) return null;
        return Shape.IsMatch(Normalised(LineText.Bare(text), card)) ? new LineReading(Name, "1", OwnName) : null;
    }

    protected override string? PrintLine(LineReading reading) =>
        reading.Parameters != "1" ? null
        : reading.Self == OwnName ? $"When {OwnName} enters, draw a card."
        : null;

    protected override string? SelfOf(CardEntity? card) => card is null ? null : OwnName;
}
