using Majik.Core.CardData;

namespace Majik.Core.CardText;

/// <summary>A line that is wholly "Infect" on a creature card with one face (CR 702.90). The parameter is "this".</summary>
public sealed class InfectFamily() : WholeLineFamily("infect", "CR 702.90", "CR 207.2")
{
    protected override LineReading? ReadLine(string text, CardEntity? card) =>
        card is not null && LineText.HasOneFace(card) && LineText.IsA(card, "Creature") && LineText.Bare(text) == "Infect"
            ? new LineReading(Name, "this")
            : null;

    protected override string? PrintLine(LineReading reading) => reading.Parameters == "this" ? "Infect" : null;
}
