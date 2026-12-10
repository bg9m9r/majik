using System.Globalization;
using System.Text.RegularExpressions;
using Majik.Core.CardData;

namespace Majik.Core.CardText;

/// <summary>
/// "This land enters tapped unless you control two or more other lands." (CR 614.1c): a fast, slow or battle land.
/// One family for each threshold wording; the parameter is the number, 2 to 5.
/// </summary>
public abstract class EntersTappedUnlessLandCountFamily(string name, string what) : WholeLineFamily(name, "CR 614.1c", "CR 305.6")
{
    private static readonly Regex Shape = new(
        @"^This land enters tapped unless you control (two|three|four|five) (or more other lands|or fewer other lands|or more basic lands)\.$",
        RegexOptions.CultureInvariant);

    protected override LineReading? ReadLine(string text, CardEntity? card) =>
        Shape.Match(text) is { Success: true } m && m.Groups[2].Value == what
            ? new LineReading(Name, LineText.NumberOf(m.Groups[1].Value).ToString(CultureInfo.InvariantCulture))
            : null;

    protected override string? PrintLine(LineReading reading) =>
        int.TryParse(reading.Parameters, NumberStyles.None, CultureInfo.InvariantCulture, out var n)
        && n is >= 2 and <= 5 && n.ToString(CultureInfo.InvariantCulture) == reading.Parameters
            ? $"This land enters tapped unless you control {LineText.NumberWord(n)} {what}."
            : null;
}

/// <summary>"... unless you control two or more other lands." (a slow land).</summary>
public sealed class EntersTappedUnlessMoreOtherLandsFamily() : EntersTappedUnlessLandCountFamily("enters-tapped-unless-more-other-lands", "or more other lands");

/// <summary>"... unless you control two or fewer other lands." (a fast land).</summary>
public sealed class EntersTappedUnlessFewerOtherLandsFamily() : EntersTappedUnlessLandCountFamily("enters-tapped-unless-fewer-other-lands", "or fewer other lands");

/// <summary>"... unless you control two or more basic lands." (a battle land).</summary>
public sealed class EntersTappedUnlessBasicLandsFamily() : EntersTappedUnlessLandCountFamily("enters-tapped-unless-basic-lands", "or more basic lands");
