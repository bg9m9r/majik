using System.Text.RegularExpressions;
using Majik.Core.CardData;

namespace Majik.Core.CardText;

/// <summary>
/// "{W/U}, {T}: Add {W}{W}, {W}{U}, or {U}{U}." (CR 605, 107.4e): a filter land. The parameters are the hybrid symbol: "W/U".
/// </summary>
public sealed class FilterManaFamily() : WholeLineFamily("filter-mana", "CR 605", "CR 107.4e")
{
    private static readonly Regex Shape = new(
        @"^\{([WUBRG])/([WUBRG])\}, \{T\}: Add \{([WUBRG])\}\{([WUBRG])\}, \{([WUBRG])\}\{([WUBRG])\}, or \{([WUBRG])\}\{([WUBRG])\}\.$",
        RegexOptions.CultureInvariant);

    private static readonly Regex Parameters = new(@"^([WUBRG])/([WUBRG])$", RegexOptions.CultureInvariant);

    protected override LineReading? ReadLine(string text, CardEntity? card)
    {
        if (Shape.Match(text) is not { Success: true } m) return null;
        var (a, b) = (m.Groups[1].Value, m.Groups[2].Value);
        var printed = string.Concat(Enumerable.Range(3, 6).Select(i => m.Groups[i].Value));
        return a != b && printed == a + a + a + b + b + b ? new LineReading(Name, $"{a}/{b}") : null;
    }

    protected override string? PrintLine(LineReading reading) =>
        Parameters.Match(reading.Parameters) is { Success: true } m && m.Groups[1].Value != m.Groups[2].Value
            ? $"{{{m.Groups[1].Value}/{m.Groups[2].Value}}}, {{T}}: Add {{{m.Groups[1].Value}}}{{{m.Groups[1].Value}}}, {{{m.Groups[1].Value}}}{{{m.Groups[2].Value}}}, or {{{m.Groups[2].Value}}}{{{m.Groups[2].Value}}}."
            : null;
}
