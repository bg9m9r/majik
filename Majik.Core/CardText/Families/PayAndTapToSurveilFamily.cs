using System.Globalization;
using System.Text.RegularExpressions;
using Majik.Core.CardData;
using Majik.Core.Keywords;

namespace Majik.Core.CardText;

/// <summary>
/// A land's "{2}{R}{W}, {T}: Surveil 1." (CR 701.46). The parameters are the cost's symbols and the number of cards:
/// "2RW;1". Only a number of cards the surveil family's proof covers is read.
/// </summary>
public sealed class PayAndTapToSurveilFamily() : WholeLineFamily("pay-and-tap-to-surveil", "CR 701.46", "CR 605")
{
    private static readonly Regex Shape = new(@"^((?:\{(?:[0-9]|[WUBRG])\})+), \{T\}: Surveil ([1-9][0-9]?)\.$", RegexOptions.CultureInvariant);

    private static readonly Regex Parameters = new(@"^([0-9WUBRG]+);([1-9][0-9]?)$", RegexOptions.CultureInvariant);

    protected override LineReading? ReadLine(string text, CardEntity? card)
    {
        if (card is null || !card.TypeLine.Split('—')[0].Contains("Land", StringComparison.Ordinal)) return null;
        if (Shape.Match(text) is not { Success: true } m) return null;
        if (int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) > KeywordActionFamilies.Get(KeywordActionFamilies.Surveil).MaxAmount) return null;
        return new LineReading(Name, LineText.Letters(m.Groups[1].Value) + ";" + m.Groups[2].Value);
    }

    protected override string? PrintLine(LineReading reading) =>
        Parameters.Match(reading.Parameters) is { Success: true } m
        && int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) <= KeywordActionFamilies.Get(KeywordActionFamilies.Surveil).MaxAmount
            ? $"{LineText.Symbols(m.Groups[1].Value)}, {{T}}: Surveil {m.Groups[2].Value}."
            : null;
}
