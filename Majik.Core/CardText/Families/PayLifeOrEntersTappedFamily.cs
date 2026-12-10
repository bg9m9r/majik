using Majik.Core.CardData;

namespace Majik.Core.CardText;

/// <summary>
/// The shock land's line (CR 305.7, 118.12): "As this land enters, you may pay 2 life. If you don't, it enters tapped."
/// The parameter is the life: "2".
/// </summary>
public sealed class PayLifeOrEntersTappedFamily() : WholeLineFamily("pay-life-or-enters-tapped", "CR 614.1c", "CR 118.12")
{
    public const string Line = "As this land enters, you may pay 2 life. If you don't, it enters tapped.";

    protected override LineReading? ReadLine(string text, CardEntity? card) => text == Line ? new LineReading(Name, "2") : null;

    protected override string? PrintLine(LineReading reading) => reading.Parameters == "2" ? Line : null;
}
