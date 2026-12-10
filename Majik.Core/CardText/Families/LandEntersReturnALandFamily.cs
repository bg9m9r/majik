using Majik.Core.CardData;

namespace Majik.Core.CardText;

/// <summary>The bounce land's line (CR 603.6a, 400.7): "When this land enters, return a land you control to its owner's hand." The parameter is "you control".</summary>
public sealed class LandEntersReturnALandFamily() : WholeLineFamily("land-enters-return-a-land", "CR 603.6a", "CR 400.7")
{
    public const string Line = "When this land enters, return a land you control to its owner's hand.";

    protected override LineReading? ReadLine(string text, CardEntity? card) => text == Line ? new LineReading(Name, "you control") : null;

    protected override string? PrintLine(LineReading reading) => reading.Parameters == "you control" ? Line : null;
}
