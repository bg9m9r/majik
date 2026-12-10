using System.Text;

namespace Majik.Codemod;

/// <summary>Prints a run: per-file summary, optional line diff, then the totals and every skipped site with its reason.</summary>
public static class ReportWriter
{
    public static void Write(TextWriter output, RunReport report, bool showDiff)
    {
        var verb = report.DryRun ? "would rewrite" : "rewrote";
        output.WriteLine($"rewrite {report.Rewrite}{(report.DryRun ? " (dry run: nothing written)" : "")}");

        foreach (var change in report.Changes)
        {
            var (added, removed) = LineDiff.Count(change.Before, change.After);
            output.WriteLine($"  {change.File}  {change.Sites} site(s)  +{added} -{removed} lines");
            if (showDiff) output.Write(LineDiff.Unified(change.Before, change.After, "    "));
        }

        output.WriteLine();
        output.WriteLine($"files scanned {report.FilesScanned}, visited {report.FilesVisited}, changed {report.Changes.Count}");
        output.WriteLine($"sites found {report.Found}: {verb} {report.Rewritten}, skipped {report.Skipped}");

        var skipped = report.Sites.Where(s => s.Outcome == SiteOutcome.Skipped).ToList();
        if (skipped.Count > 0)
        {
            output.WriteLine();
            output.WriteLine("skipped, by reason:");
            foreach (var group in skipped.GroupBy(s => s.Note).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal))
                output.WriteLine($"  {group.Count(),5}  {group.Key}");
            output.WriteLine();
            output.WriteLine("skipped sites (file:line  reason):");
            foreach (var s in skipped.OrderBy(s => s.File, StringComparer.Ordinal).ThenBy(s => s.Line))
                output.WriteLine($"  {s.File}:{s.Line}  {s.Note}");
        }

        foreach (var error in report.Errors) output.WriteLine($"ERROR {error}");
    }
}

/// <summary>A small line diff (longest common subsequence): files are a few hundred lines, so it is cheap.</summary>
internal static class LineDiff
{
    private enum Kind { Same, Added, Removed }

    public static (int Added, int Removed) Count(string before, string after)
    {
        var ops = Diff(Lines(before), Lines(after));
        return (ops.Count(o => o.Kind == Kind.Added), ops.Count(o => o.Kind == Kind.Removed));
    }

    public static string Unified(string before, string after, string indent, int context = 1)
    {
        var ops = Diff(Lines(before), Lines(after));
        var keep = new bool[ops.Count];
        for (var i = 0; i < ops.Count; i++)
            if (ops[i].Kind != Kind.Same)
                for (var j = Math.Max(0, i - context); j <= Math.Min(ops.Count - 1, i + context); j++) keep[j] = true;
        var sb = new StringBuilder();
        var gap = false;
        for (var i = 0; i < ops.Count; i++)
        {
            if (!keep[i]) { gap = true; continue; }
            if (gap) sb.Append(indent).AppendLine("...");
            gap = false;
            var mark = ops[i].Kind switch { Kind.Added => '+', Kind.Removed => '-', _ => ' ' };
            sb.Append(indent).Append(mark).Append(' ').AppendLine(ops[i].Text.TrimEnd());
        }
        return sb.ToString();
    }

    private static string[] Lines(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

    private static List<(Kind Kind, string Text)> Diff(string[] a, string[] b)
    {
        // Trim the common head and tail first: the usual change is a few lines in a long file.
        var start = 0;
        while (start < a.Length && start < b.Length && a[start] == b[start]) start++;
        var endA = a.Length;
        var endB = b.Length;
        while (endA > start && endB > start && a[endA - 1] == b[endB - 1]) { endA--; endB--; }

        var ops = new List<(Kind, string)>();
        for (var i = 0; i < start; i++) ops.Add((Kind.Same, a[i]));
        // LCS table over the middle only.
        var n = endA - start;
        var m = endB - start;
        var table = new int[n + 1, m + 1];
        for (var i = n - 1; i >= 0; i--)
            for (var j = m - 1; j >= 0; j--)
                table[i, j] = a[start + i] == b[start + j] ? table[i + 1, j + 1] + 1 : Math.Max(table[i + 1, j], table[i, j + 1]);
        int x = 0, y = 0;
        while (x < n && y < m)
        {
            if (a[start + x] == b[start + y]) { ops.Add((Kind.Same, a[start + x])); x++; y++; }
            else if (table[x + 1, y] >= table[x, y + 1]) ops.Add((Kind.Removed, a[start + x++]));
            else ops.Add((Kind.Added, b[start + y++]));
        }
        while (x < n) ops.Add((Kind.Removed, a[start + x++]));
        while (y < m) ops.Add((Kind.Added, b[start + y++]));
        for (var i = endA; i < a.Length; i++) ops.Add((Kind.Same, a[i]));
        return ops;
    }
}
