using System.Text.RegularExpressions;
using Majik.Core.ValueObjects;

namespace Majik.Core.CardData;

/// <summary>
/// CR 702.74a — a printed evoke cost: its mana part (<see cref="ManaCost.Zero"/>
/// when the cost is only "exile a [color] card from your hand") and the colour
/// of the card to exile, if any (Solitude: "Evoke—Exile a white card from
/// your hand.").
/// </summary>
public sealed record EvokeDescriptor(ManaCost ManaCost, ManaColor? PitchColor);

/// <summary>CR 702.138a — a printed escape cost: its mana and how many other
/// cards of the graveyard it exiles.</summary>
public sealed record EscapeDescriptor(ManaCost ManaCost, int ExileCount);

/// <summary>
/// Reads the printed kicker (CR 702.33a) and evoke (CR 702.74a) costs from a
/// card's oracle text when a deck card is built, so the priority prompt can
/// offer them as ways to cast the card (CR 601.2b) without per-card wiring.
/// Only the plain forms are read: one kicker mana cost ("Kicker {1}{B}"), an
/// evoke mana cost ("Evoke {R/G}{R/G}") or an evoke that exiles a card of one
/// colour from hand. Anything else (a non-mana kicker, two kicker costs,
/// multikicker) returns null.
/// </summary>
public static class PrintedCastCostParser
{
    private static readonly Regex KickerLine = new(
        @"^Kicker ((?:\{[^}]+\})+)\s*(?:\(.*)?$", RegexOptions.Multiline | RegexOptions.CultureInvariant);

    private static readonly Regex EvokeManaLine = new(
        @"^Evoke ((?:\{[^}]+\})+)\s*(?:\(.*)?$", RegexOptions.Multiline | RegexOptions.CultureInvariant);

    private static readonly Regex EvokePitchLine = new(
        @"^Evoke\s*[—\-–]\s*Exile an? (white|blue|black|red|green) card from your hand\.",
        RegexOptions.Multiline | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>CR 702.33a — the kicker mana cost, or null.</summary>
    // "Escape—{3}{B}, Exile five other cards from your graveyard."
    private static readonly Regex EscapeLine = new(
        @"^Escape\s*[—\-–]\s*((?:\{[^}]+\})+),\s*Exile (an?|one|two|three|four|five|six|seven|eight|nine|ten|\d+) other cards? from your graveyard\.",
        RegexOptions.Multiline | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>
    /// CR 702.138a — the printed escape cost ("Escape—[mana], Exile N other
    /// cards from your graveyard."), or null. A cost that exiles something
    /// else (Nethergoyf's "any number of other cards ... with four or more
    /// card types among them") is not this shape and gives null.
    /// </summary>
    public static EscapeDescriptor? Escape(string? oracle)
    {
        if (string.IsNullOrEmpty(oracle)) return null;
        var m = EscapeLine.Match(oracle.Replace("\r", ""));
        if (!m.Success) return null;
        var count = m.Groups[2].Value.ToLowerInvariant() switch
        {
            "a" or "an" or "one" => 1, "two" => 2, "three" => 3, "four" => 4, "five" => 5,
            "six" => 6, "seven" => 7, "eight" => 8, "nine" => 9, "ten" => 10,
            var digits => int.Parse(digits, System.Globalization.CultureInfo.InvariantCulture),
        };
        return count > 0 ? new EscapeDescriptor(ManaCost.Parse(m.Groups[1].Value), count) : null;
    }

    public static ManaCost? Kicker(string? oracle)
    {
        if (string.IsNullOrEmpty(oracle)) return null;
        var m = KickerLine.Match(oracle.Replace("\r", ""));
        return m.Success ? ManaCost.Parse(m.Groups[1].Value) : null;
    }

    /// <summary>CR 702.118a — the spectacle cost ("Spectacle {R}"), or null.
    /// Read with the same rule as <see cref="SpectacleBinder"/>.</summary>
    public static ManaCost? Spectacle(string? oracle) =>
        SpectacleBinder.TryParseCost(oracle, out var cost) ? cost : null;

    /// <summary>CR 702.74a — the evoke cost, or null.</summary>
    public static EvokeDescriptor? Evoke(string? oracle)
    {
        if (string.IsNullOrEmpty(oracle)) return null;
        var text = oracle.Replace("\r", "");
        var mana = EvokeManaLine.Match(text);
        if (mana.Success) return new EvokeDescriptor(ManaCost.Parse(mana.Groups[1].Value), null);
        var pitch = EvokePitchLine.Match(text);
        if (!pitch.Success) return null;
        var color = pitch.Groups[1].Value.ToLowerInvariant() switch
        {
            "white" => ManaColor.White,
            "blue" => ManaColor.Blue,
            "black" => ManaColor.Black,
            "red" => ManaColor.Red,
            _ => ManaColor.Green,
        };
        return new EvokeDescriptor(ManaCost.Zero, color);
    }
}
