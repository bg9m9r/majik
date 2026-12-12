using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Majik.Core.CardText;
using Majik.Core.Definitions;
using Majik.Core.Layers;

namespace Majik.Core.Api.Tests.NodePilot;

/// <summary>Diagnose a refused component by feeding it back to the same reader as the frame.
/// Issue ownership is by mechanism, never by occurrence or card name.</summary>
internal static class UnreadInventory
{
    internal const string OwnerDecision = "refused by owner decision (majik.project#184)";

    private static readonly HashSet<(string Card, int Line)> OwnerRefusals =
    [
        ("Baton of Morale", 1),
        ("Beast Walkers", 1),
        ("Helm of Chatzuk", 1),
        ("Icatian Infantry", 2),
        ("Soraya the Falconer", 2),
        ("Urza's Avenger", 1),
        ("Urza's Engine", 2),
        ("Urza's Engine", 3),
    ];

    internal static bool IsOwnerRefusal(PilotSlice.SliceLine line) =>
        OwnerRefusals.Contains((line.Card.Name, line.Number));

    internal static bool RefersToBanding(string text) =>
        Regex.IsMatch(text, @"\b(?:banding|bands? with other|banded with)\b", RegexOptions.IgnoreCase);

    internal static string PathOfTable([CallerFilePath] string file = "") =>
        Path.Combine(Path.GetDirectoryName(file)!, "unread.tsv");

    internal static string Table(IEnumerable<NodeReaderGuardTests.Outcome> outcomes)
    {
        var rows = new List<string> { "Grouping key\tUnread occurrences\tFailed reader and phrase\tIssue" };
        foreach (var group in outcomes.Where(o => o.Line.Frozen && (o.Tree is null || o.Line.Printed != o.Rendered))
                     .GroupBy(o => o.Line.Normalised).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var reasons = group.Select(o => Diagnose(o.Line)).Distinct().ToList();
            rows.Add(string.Join('\t', group.Key, group.Count(),
                string.Join(" | ", reasons.Select(r => r.Reason)), string.Join(", ", reasons.Select(r => r.Issue).Distinct())));
        }
        return string.Join('\n', rows) + "\n";
    }

    private static (string Reason, string Issue) Diagnose(PilotSlice.SliceLine line) =>
        IsOwnerRefusal(line) ? (OwnerDecision, "majik.project#184") : DiagnoseReader(line);

    private static (string Reason, string Issue) DiagnoseReader(PilotSlice.SliceLine line)
    {
        var session = Grammar.Engine.Start(line.Card);
        var split = line.Printed.Split(": ", 2);
        var cost = split[0];
        var dash = cost.IndexOf(" — ", StringComparison.Ordinal);
        if (dash >= 0)
        {
            var word = cost[..dash];
            if (word == "Max speed" && split[1].StartsWith("Creatures and Vehicles you control ", StringComparison.Ordinal))
                return ("Subject reader refused Creatures and Vehicles you control", "#5455");
            cost = cost[(dash + 3)..];
        }
        foreach (var part in cost.Split(", "))
        {
            if (session.Read<CostDef>(NodeKind.Cost, new(part, line.Card)) is not null) continue;
            var issue = part switch
            {
                _ when part.Contains("{S}") => 5451,
                _ when part.Contains("/P}") => 5452,
                _ when part.StartsWith("Discard ") => 5454,
                _ when part.StartsWith("Sacrifice ") => 5468,
                _ => throw new InvalidOperationException($"Unowned cost: {part}"),
            };
            return ($"Cost reader refused {part}", $"#{issue}");
        }

        var effect = split[1].TrimEnd('.');
        const string end = " until end of turn";
        if (!effect.EndsWith(end, StringComparison.Ordinal) && effect.Contains("for as long as"))
            return ("Duration reader refused " + effect[effect.IndexOf("for as long as", StringComparison.Ordinal)..], "#5453");
        if (Regex.Matches(effect, @"\bgets? [+-]").Count > 1)
            return ("Effect reader cannot bind two independent P/T changes", "#5469");
        var verb = Regex.Match(effect, @"\b(?:gets?|gains?)\b");
        var subject = effect[..verb.Index].TrimEnd();
        if (session.Read<Affected>(NodeKind.Filter, new(subject, line.Card)) is not null)
            throw new InvalidOperationException($"Unowned effect: {effect}");

        var self = SelfReference.Normalise(subject, line.Card);
        int owner;
        if (subject.StartsWith("Target attacking ") && subject.Contains(" or ")) owner = 5449;
        else if (subject.Contains("target", StringComparison.OrdinalIgnoreCase))
        {
            if (subject.Contains(" each") || subject.StartsWith("Two ") || subject.StartsWith("Up to ")) owner = 5458;
            else if (self.Contains(SelfReference.Mark) && !subject.Contains("blocking this")) owner = 5429;
            else owner = 5457;
        }
        else if (subject == "The chosen creature") owner = 5458;
        else if (subject.Length > 0 && line.Card.Name.StartsWith(subject + " ", StringComparison.Ordinal)) owner = 5467;
        else if (subject.StartsWith("Each ", StringComparison.Ordinal) || subject.Contains("creatures ", StringComparison.OrdinalIgnoreCase)
            || subject.Contains(" and each other ", StringComparison.Ordinal)) owner = 5456;
        else throw new InvalidOperationException($"Unowned subject: {subject}");
        return ($"Subject reader refused {subject}", $"#{owner}");
    }
}
