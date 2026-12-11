using System.Text.RegularExpressions;
using Majik.Core.CardData;

namespace Majik.Core.CardText;

/// <summary>
/// A printed line that is wholly "{T}: Add [mana]." (CR 605.1a): one colour, a choice of colours, more than one mana
/// of fixed colours, or one mana of any color. The parameters are the mana as the citation names it: "G", "B or G or U",
/// "CC", "any color". A line with another cost ("{1}, {T}: Add {U}{B}."), a rider ("… This land deals 1 damage to
/// you.", "Spend this mana only …") or a counted amount ("for each") is not this family's.
/// </summary>
public sealed class TapForManaFamily : WholeLineFamily
{
    public TapForManaFamily() : base("tap-for-mana", "CR 605.1a", "CR 106.4") => Info = Info with
    {
        Exclusions =
        [
            new ScenarioExclusion(Scenario.LastKnownInformation,
                "CR 605.3b: a mana ability resolves immediately after it is activated, so its source cannot leave or change before it resolves"),
        ],
    };

    private const string Symbol = @"\{[WUBRGC]\}";

    private static readonly Regex Shape = new(
        @"^\{T\}: Add (?:(?<fixed>(?:" + Symbol + @")+)"
        + @"|(?<a>" + Symbol + @") or (?<b>" + Symbol + @")"
        + @"|(?<a>" + Symbol + @"), (?<b>" + Symbol + @"), or (?<c>" + Symbol + @")"
        + @"|(?<any>one mana of any color))\.$",
        RegexOptions.CultureInvariant);

    private static readonly Regex Fixed = new(@"^[WUBRGC]+$", RegexOptions.CultureInvariant);

    private static readonly Regex Choice = new(@"^[WUBRGC](?: or [WUBRGC]){1,2}$", RegexOptions.CultureInvariant);

    /// <summary>The five colours "one mana of any color" offers.</summary>
    public static readonly IReadOnlyList<string> AnyColor = ["W", "U", "B", "R", "G"];

    /// <summary>The mana of each choice the parameters print, as a mana string: "G"; "B", "G", "U"; "CC"; the five
    /// colours for "any color". Empty for parameters the family does not read.</summary>
    public static IReadOnlyList<string> OptionsOf(string parameters) =>
        parameters == "any color" ? AnyColor
        : Choice.IsMatch(parameters) ? parameters.Split(" or ")
        : Fixed.IsMatch(parameters) ? [parameters]
        : [];

    protected override LineReading? ReadLine(string text, CardEntity? card)
    {
        if (Shape.Match(text) is not { Success: true } m) return null;
        if (m.Groups["any"].Success) return new LineReading(Name, "any color");
        if (m.Groups["fixed"].Success) return new LineReading(Name, LineText.Letters(m.Groups["fixed"].Value));
        var options = new[] { m.Groups["a"], m.Groups["b"], m.Groups["c"] }.Where(g => g.Success).Select(g => LineText.Letters(g.Value)).ToList();
        // The same colour twice is no choice the rules know.
        return options.Distinct().Count() == options.Count ? new LineReading(Name, string.Join(" or ", options)) : null;
    }

    protected override string? PrintLine(LineReading reading)
    {
        var p = reading.Parameters;
        if (p == "any color") return "{T}: Add one mana of any color.";
        if (Fixed.IsMatch(p)) return $"{{T}}: Add {LineText.Symbols(p)}.";
        if (!Choice.IsMatch(p)) return null;
        var options = p.Split(" or ");
        if (options.Distinct().Count() != options.Length) return null;
        var symbols = options.Select(LineText.Symbols).ToList();
        return options.Length == 2 ? $"{{T}}: Add {symbols[0]} or {symbols[1]}." : $"{{T}}: Add {symbols[0]}, {symbols[1]}, or {symbols[2]}.";
    }
}
