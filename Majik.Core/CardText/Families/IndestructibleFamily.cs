using Majik.Core.CardData;

namespace Majik.Core.CardText;

/// <summary>A line that is wholly "Indestructible" on a permanent card with one face (CR 702.12). The parameter is "this".</summary>
public sealed class IndestructibleFamily() : WholeLineFamily("indestructible", "CR 702.12", "CR 207.2")
{
    protected override LineReading? ReadLine(string text, CardEntity? card) =>
        card is not null && LineText.HasOneFace(card) && !LineText.IsA(card, "Instant") && !LineText.IsA(card, "Sorcery")
        && LineText.Bare(text) == "Indestructible"
            ? new LineReading(Name, "this")
            : null;

    protected override string? PrintLine(LineReading reading) => reading.Parameters == "this" ? "Indestructible" : null;
}
