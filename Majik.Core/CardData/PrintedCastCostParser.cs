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
