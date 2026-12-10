using Majik.Core.CardData;

namespace Majik.Core.CardText;

/// <summary>A line that is wholly "Flash" on a permanent card (not a land) with one face (CR 702.36). The parameter is "this".</summary>
public sealed class FlashFamily() : WholeLineFamily("flash", "CR 702.36", "CR 207.2")
{
    protected override LineReading? ReadLine(string text, CardEntity? card) =>
        card is not null && LineText.HasOneFace(card) && !LineText.IsA(card, "Instant") && !LineText.IsA(card, "Sorcery")
        && !LineText.IsA(card, "Land") && LineText.Bare(text) == "Flash"
            ? new LineReading(Name, "this")
            : null;

    protected override string? PrintLine(LineReading reading) => reading.Parameters == "this" ? "Flash" : null;
}
