using System.Globalization;
using System.Reflection;
using Majik.Core.CardData;
using Majik.Core.CardText;
using Xunit.Sdk;

namespace Majik.TestSupport;

/// <summary>A test's claim on one printed line. Modes use their one-based printed positions.</summary>
public sealed record LineProofClaim(string Test, IReadOnlyList<int> Modes, bool IsRestrictionCheck = false,
    MethodInfo? Method = null, DataAttribute? Case = null);

/// <summary>Accepts claims on a modal line only when they show every required mode in play (CR 700.2).</summary>
public static class ModalProofCoverage
{
    /// <summary>
    /// Returns the citations a generated proof row can name. An unclaimed row stays open.
    /// A three-seat row asks only for the parts that use its wording, including the header if it uses that wording.
    /// </summary>
    public static IReadOnlyList<string> TestsOf(
        string card, PrintedLine line, IEnumerable<LineProofClaim> claims, OpponentWordings wording = OpponentWordings.None)
    {
        var tests = claims.ToList();
        if (tests.Count == 0) return [];

        var context = $"{card} line {line.Number}";
        if (wording != OpponentWordings.None) context += $" ({OpponentWording.Name(wording)})";
        var required = line.Parts
            .Where(part => wording == OpponentWordings.None
                ? !line.IsModal || part.Section.Kind == SectionKind.Mode
                : OpponentWording.Of(part.Text).HasFlag(wording))
            .Select(part => part.Section.Kind == SectionKind.Mode
                ? int.Parse(part.Section.Label, CultureInfo.InvariantCulture)
                : 0)
            .ToHashSet();
        var covered = new HashSet<int>();
        foreach (var test in tests)
        {
            IReadOnlyList<int> positions = test.Modes.Count == 0 ? [0] : test.Modes;
            if (test.Modes.Any(mode => mode <= 0) || (test.IsRestrictionCheck && test.Modes.Count == 0)
                || positions.Any(position => !required.Contains(position)))
            {
                throw new InvalidOperationException(
                    $"{context}: {test.Test} claims {string.Join(", ", positions.Select(Label))}. " +
                    $"Name the printed positions exercised by the test. Expected {string.Join(", ", required.Order().Select(Label))}.");
            }
            if (!test.IsRestrictionCheck) covered.UnionWith(positions);
        }

        var missing = required.Except(covered).Order().Select(Label).ToList();
        if (missing.Count > 0)
            throw new InvalidOperationException($"{context}: no game plays {string.Join(", ", missing)}.");

        return tests.Select(test => test.Test).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
    }

    private static string Label(int position) => position == 0 ? "the line or header" : $"mode {position}";
}
