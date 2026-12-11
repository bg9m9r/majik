using System.Globalization;

namespace Majik.Core.Api.Tests.Catalog;

/// <summary>The frozen L11 reader comparison in PR #5460, joined on card, line and exact printed text.</summary>
internal sealed class CatalogPilotSnapshot
{
    internal const string DirectoryVariable = "MAJIK_CATALOG_PILOT_DIR";
    internal const string RevisionVariable = "MAJIK_CATALOG_PILOT_REV";
    internal const string TopVariable = "MAJIK_CATALOG_PLAN_TOP";

    private readonly Dictionary<(string Card, int Line, string Printed), Reading> readings = new();

    internal sealed record Reading(bool RoundTripped, string[] Issues);
    internal string Revision { get; }

    private CatalogPilotSnapshot(string revision) => Revision = revision;

    internal Reading? Find(AbilityCatalog.Occurrence occurrence) =>
        readings.GetValueOrDefault((occurrence.Card, occurrence.Line, occurrence.Printed));

    internal static CatalogPilotSnapshot Read(string revision, IEnumerable<string> cohort, IEnumerable<string> unread)
    {
        var snapshot = new CatalogPilotSnapshot(revision);
        var byKey = cohort.Skip(1).Select(l => l.Split('\t')).ToLookup(f => f[4], StringComparer.Ordinal);
        var refused = unread.Skip(1).Select(l => l.Split('\t')).ToDictionary(f => f[0], StringComparer.Ordinal);
        foreach (var (key, row) in refused)
        {
            if (!byKey.Contains(key))
                throw new InvalidDataException($"L11 unread key is outside the frozen cohort: {key}");
            if (!int.TryParse(row[1], CultureInfo.InvariantCulture, out var count) || count < 1 || count > byKey[key].Count())
                throw new InvalidDataException($"L11 unread count is inconsistent for {key}");
        }
        foreach (var group in byKey)
        {
            var read = !refused.TryGetValue(group.Key, out var row);
            // If only some occurrences in a group failed, the frozen tables cannot identify which ones.
            var issues = !read && int.Parse(row![1], CultureInfo.InvariantCulture) == group.Count()
                ? CatalogDemand.IssueIds(row[3]) : [];
            foreach (var fields in group)
                snapshot.readings.Add((fields[0], int.Parse(fields[1], CultureInfo.InvariantCulture), fields[3]), new Reading(read, issues));
        }
        return snapshot;
    }
}
