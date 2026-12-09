namespace Majik.TestSupport;

/// <summary>
/// #4898 — a checked-in snapshot kept as one JSON file for each record, so that
/// two changes meet only when they change the same record. The folder holds
/// exactly the expected files: a missing, changed or left-over one is a
/// difference.
/// </summary>
public static class FolderSnapshot
{
    /// <summary>
    /// One line for each file of <paramref name="folder"/> that does not match
    /// <paramref name="expected"/> (file text by path under the folder, forward
    /// slashes). Line endings do not count. Empty when the snapshot is current.
    /// </summary>
    public static IReadOnlyList<string> Differences(string folder, IReadOnlyDictionary<string, string> expected)
    {
        RefuseNamesThatDifferOnlyInCase(expected.Keys);
        var committed = Committed(folder);
        var differences = new List<string>();
        foreach (var name in expected.Keys.Union(committed, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            if (!committed.Contains(name)) differences.Add($"{name}: not in the snapshot");
            else if (!expected.TryGetValue(name, out var text)) differences.Add($"{name}: in the snapshot, but there is no such record any more");
            else if (FirstDifferentLine(text, File.ReadAllText(Path.Combine(folder, name))) is { } line) differences.Add($"{name}: {line}");
        }

        return differences;
    }

    /// <summary>Makes <paramref name="folder"/> hold exactly <paramref name="expected"/>.</summary>
    public static void Write(string folder, IReadOnlyDictionary<string, string> expected)
    {
        RefuseNamesThatDifferOnlyInCase(expected.Keys);

        // Removed first: on Windows a file renamed in case only is the same file.
        foreach (var stale in Committed(folder).Where(name => !expected.ContainsKey(name)))
        {
            File.Delete(Path.Combine(folder, stale));
        }

        foreach (var (name, text) in expected)
        {
            var path = Path.Combine(folder, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, Lf(text));
        }
    }

    private static HashSet<string> Committed(string folder) =>
        Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*.json", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(folder, path).Replace('\\', '/'))
                .ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);

    private static void RefuseNamesThatDifferOnlyInCase(IEnumerable<string> names)
    {
        var clash = names.GroupBy(n => n, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (clash is not null)
        {
            throw new InvalidOperationException(
                $"The snapshot files {string.Join(" and ", clash)} differ only in case: a case-insensitive disk keeps one of them.");
        }
    }

    private static string Lf(string text) => text.Replace("\r\n", "\n");

    private static string? FirstDifferentLine(string expected, string committed)
    {
        var now = Lf(expected).Split('\n');
        var was = Lf(committed).Split('\n');
        for (var i = 0; i < Math.Max(now.Length, was.Length); i++)
        {
            var a = i < now.Length ? now[i] : "(end of file)";
            var b = i < was.Length ? was[i] : "(end of file)";
            if (a != b) return $"line {i + 1} is now \"{a.Trim()}\", the snapshot has \"{b.Trim()}\"";
        }

        return null;
    }
}
