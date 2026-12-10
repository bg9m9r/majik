using System.Text.RegularExpressions;
using Majik.Core.Cards.Types;
using Majik.Core.ValueObjects;

namespace Majik.Core.CardData;

/// <summary>
/// CR 702.34 — extracts the "Flashback—[cost]" or "Flashback {cost}" line
/// from oracle text. The flashback cost may be:
///   - a mana cost: "Flashback {4}{R}" (Firebolt)
///   - a non-mana sacrifice: "Flashback—Sacrifice a Mountain." (Lava Dart)
///   - a combination: "Flashback {1}{R}, Sacrifice a Mountain." (hypothetical)
///   - tapping creatures: "Flashback—Tap three untapped white creatures you
///     control." (Battle Screech)
/// Any other part ("Pay 3 life", "Discard X cards") is returned in
/// <see cref="FlashbackDescriptor.UnsupportedCost"/>.
///
/// Returns <see cref="FlashbackDescriptor"/> with the parsed parts so
/// callers (e.g. <c>FlashbackAlternativeCost</c> + an
/// <c>IAdditionalCost</c> rider) can build the cost objects at cast time.
///
/// <para>
/// Returns <c>null</c> when no flashback line is present. Doesn't bind the
/// spell's effects — that's still <see cref="OracleSpellBinder"/>'s job.
/// Flashback parsing is separate because the rules subsystem already
/// knows the printed-cost path; we only need to expose the alternative.
/// </para>
/// </summary>
public static class FlashbackOracleParser
{
    // Em-dash and plain dash both accepted (Scryfall normalizes to em-dash).
    private static readonly Regex FlashbackLine = new(
        @"flashback\s*(?:[—\-–]|\s)\s*(?<cost>[^.\n\r]+?)(?:\.|$)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ManaCostPattern = new(
        @"\{[^}]+\}", RegexOptions.Compiled);

    private static readonly Regex SacrificeBasicLand = new(
        @"sacrifice\s+a\s+(plains|island|swamp|mountain|forest|wastes?)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // One comma-separated part of the cost.
    private static readonly Regex ManaPart = new(@"^(?:\{[^}]+\})+$", RegexOptions.Compiled);
    private static readonly Regex SacrificePart = new(
        @"^sacrifice\s+a\s+(?:plains|island|swamp|mountain|forest|wastes?)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    // #4700 — Cabal Therapy.
    private static readonly Regex SacrificeCreaturePart = new(
        @"^sacrifice\s+a\s+creature$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex TapCreaturesPart = new(
        @"^tap\s+(?<n>one|two|three|four|five|\d+)\s+untapped\s+white\s+creatures\s+you\s+control$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static FlashbackDescriptor? TryParse(string? oracleText)
    {
        if (string.IsNullOrWhiteSpace(oracleText)) return null;

        var match = FlashbackLine.Match(oracleText);
        if (!match.Success) return null;

        var costText = match.Groups["cost"].Value.Trim();
        if (costText.Length == 0) return null;

        // Mana portion: glue together any {...} symbols.
        var manaSymbols = ManaCostPattern.Matches(costText);
        var manaText = string.Concat(manaSymbols.Select(m => m.Value));
        var manaCost = string.IsNullOrEmpty(manaText) ? ManaCost.Zero : ManaCost.Parse(manaText);

        // Sacrifice-basic-land rider (Lava Dart-style).
        CardSubtype? sacrificeBasicLand = null;
        var sacMatch = SacrificeBasicLand.Match(costText);
        if (sacMatch.Success)
        {
            sacrificeBasicLand = ParseBasicLandSubtype(sacMatch.Groups[1].Value);
        }

        // Every part of the cost must be one this parser understands; the
        // rest ("Pay 3 life", "Discard X cards", ...) is reported, so a
        // caller does not offer a flashback with a cost it would not charge.
        var tapWhiteCreatures = 0;
        var sacrificeCreature = false;
        var unsupported = new List<string>();
        foreach (var raw in costText.Split(','))
        {
            var part = raw.Trim();
            if (part.Length == 0 || ManaPart.IsMatch(part) || SacrificePart.IsMatch(part)) continue;
            if (SacrificeCreaturePart.IsMatch(part))
            {
                sacrificeCreature = true;
                continue;
            }
            var tap = TapCreaturesPart.Match(part);
            if (tap.Success)
            {
                tapWhiteCreatures = ParseCount(tap.Groups["n"].Value);
                continue;
            }
            unsupported.Add(part);
        }

        return new FlashbackDescriptor(manaCost, sacrificeBasicLand, costText)
        {
            TapUntappedWhiteCreatures = tapWhiteCreatures,
            SacrificeACreature = sacrificeCreature,
            UnsupportedCost = unsupported.Count == 0 ? null : string.Join(", ", unsupported),
        };
    }

    private static int ParseCount(string s) => s.ToLowerInvariant() switch
    {
        "one" => 1,
        "two" => 2,
        "three" => 3,
        "four" => 4,
        "five" => 5,
        _ => int.Parse(s, System.Globalization.CultureInfo.InvariantCulture),
    };

    private static CardSubtype ParseBasicLandSubtype(string s) =>
        s.Trim().ToLowerInvariant() switch
        {
            "plains" => CardSubtype.Plains,
            "island" => CardSubtype.Island,
            "swamp" => CardSubtype.Swamp,
            "mountain" => CardSubtype.Mountain,
            "forest" => CardSubtype.Forest,
            // Wastes is technically a basic land but isn't tracked as a
            // subtype on the CardSubtype enum at time of writing; treat
            // singular/plural both as Forest's neighbour-of-last-resort.
            "wastes" or "waste" => CardSubtype.Forest,
            _ => throw new ArgumentException($"Unknown basic land subtype '{s}'."),
        };
}

/// <summary>
/// Parsed shape of a "Flashback—<cost>" line.
///
///   - <see cref="ManaCost"/>: the mana portion (may be
///     <see cref="Majik.Core.ValueObjects.ManaCost.Zero"/> when the
///     flashback is purely non-mana, e.g. Lava Dart).
///   - <see cref="SacrificeBasicLandSubtype"/>: when present, the caller
///     should attach a <c>SacrificeBasicLandCost</c> alongside the
///     <c>FlashbackAlternativeCost</c> via <see cref="Majik.Core.Game.SpellCastFlow"/>'s
///     <c>additionalCosts</c> parameter.
///   - <see cref="RawCostText"/>: original text after the em-dash, for
///     diagnostics / unrecognized riders.
/// </summary>
public sealed record FlashbackDescriptor(
    ManaCost ManaCost,
    CardSubtype? SacrificeBasicLandSubtype,
    string RawCostText)
{
    /// <summary>"Tap N untapped white creatures you control" (Battle
    /// Screech): N, or 0 when the cost has no such part.</summary>
    public int TapUntappedWhiteCreatures { get; init; }

    /// <summary>"Sacrifice a creature" (Cabal Therapy).</summary>
    public bool SacrificeACreature { get; init; }

    /// <summary>Parts of the cost this parser does not understand ("Pay 3
    /// life", "Discard X cards"), or null. A caller must not offer the
    /// flashback when this is set: it could not charge the whole cost.</summary>
    public string? UnsupportedCost { get; init; }
}
