using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Majik.TestSupport;

/// <summary>
/// #4869 â€” a count that only falls, with no checked-in total. A guard counts
/// something in the tree it runs in and in the tree of <c>main</c> it was
/// branched from (read through git), and fails when a count is higher than
/// there. So the committed value is main's own, two changes that each lower a
/// count never edit the same line, and a rise still fails.
///
/// <para>The base is <c>MAJIK_RATCHET_BASE</c> when set (CI sets <c>HEAD^1</c>:
/// what the change is merged onto, on a pull request and in the merge queue
/// alike), else the merge base of <c>HEAD</c> and <c>origin/main</c>.
/// <c>MAJIK_RATCHET_BASE=none</c> turns the comparison off for a tree with no
/// history (a source archive).</para>
///
/// <para>An intended rise (a newly banned member, a new cell that records a
/// defect) is a row in <c>Majik.TestSupport/ratchet-growth.tsv</c>:
/// <c>ratchet, key, from, to, why</c>. It allows the key to go from exactly
/// <c>from</c> on main up to <c>to</c>, so it is spent once merged.</para>
/// </summary>
public static class Ratchet
{
    public const string BaseVariable = "MAJIK_RATCHET_BASE";
    public const string GrowthFile = "Majik.TestSupport/ratchet-growth.tsv";

    /// <summary>A tree of the repository: the working tree, or main's.</summary>
    public interface ITree
    {
        /// <summary>The text of a file (path from the repository root, forward
        /// slashes), or null when the tree has no such file.</summary>
        string? Read(string path);

        /// <summary>Bytes of a required binary input, such as the compressed card pool.</summary>
        byte[] ReadBytes(string path);

        /// <summary>The files under a folder, as paths from the repository root.</summary>
        IReadOnlyList<string> Files(string folder);

        /// <summary>Files containing a match for the supplied extended regular expression.</summary>
        IReadOnlyList<string> MatchingFiles(string folder, string pattern) =>
            Files(folder).Where(path => System.Text.RegularExpressions.Regex.IsMatch(Read(path) ?? "", pattern)).ToList();
        /// <summary>Files containing a literal, to narrow a source scan before reading the matching files.</summary>
        IReadOnlyList<string> FilesContaining(string folder, string extension, string literal) =>
            [.. Files(folder).Where(file => file.EndsWith(extension, StringComparison.Ordinal)
                && Read(file)?.Contains(literal, StringComparison.Ordinal) == true)];
    }

    /// <summary>The tree the test runs in.</summary>
    public static ITree Working => new WorkingTree(RepoRoot());

    /// <summary>The merge-base tree used for set comparisons. Null only in archive mode.</summary>
    public static ITree? Base => BaseCommit(RepoRoot()) is { } commit ? new CommittedTree(RepoRoot(), commit) : null;

    /// <summary>
    /// What rose: one line per key that <paramref name="count"/> finds more
    /// often in the working tree than on main, and per growth row that must
    /// go. Empty when nothing rose.
    /// </summary>
    public static IReadOnlyList<string> Rises(string ratchet, Func<ITree, IReadOnlyDictionary<string, int>> count)
    {
        var root = RepoRoot();
        var working = new WorkingTree(root);
        var baseCommit = BaseCommit(root);
        if (baseCommit is null) return [];

        return Compare(ratchet, count(working), count(new CommittedTree(root, baseCommit)), GrowthRows(working, ratchet));
    }

    /// <summary>The comparison itself, for the guard's own tests.</summary>
    public static IReadOnlyList<string> Compare(
        string ratchet,
        IReadOnlyDictionary<string, int> now,
        IReadOnlyDictionary<string, int> onMain,
        IReadOnlyList<Growth> growth)
    {
        var problems = new List<string>();
        foreach (var (key, uses) in now.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var was = onMain.GetValueOrDefault(key);
            var allowed = growth.Where(g => g.Key == key && g.From == was).Select(g => g.To).Append(was).Max();
            if (uses > allowed)
            {
                problems.Add(
                    $"{ratchet}: {key}: {uses}, and {was} on main. It only falls. If the rise is intended, add the row " +
                    $"\"{ratchet}<TAB>{key}<TAB>{was}<TAB>{uses}<TAB>why\" to {GrowthFile}");
            }
        }

        foreach (var row in growth.Where(g => now.GetValueOrDefault(g.Key) <= g.From))
        {
            problems.Add(
                $"{ratchet}: {row.Key}: the growth row {row.From} -> {row.To} in {GrowthFile} is spent " +
                $"(the count is {now.GetValueOrDefault(row.Key)}): delete it, or it would allow the same rise again");
        }

        return problems;
    }

    /// <summary>A row of <see cref="GrowthFile"/>.</summary>
    public sealed record Growth(string Key, int From, int To);

    /// <summary>The rows of a tab-separated file: no blank line, no <c>#</c> comment.</summary>
    public static IEnumerable<string[]> Rows(string? text) =>
        (text ?? string.Empty).Split('\n')
            .Select(l => l.TrimEnd('\r'))
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .Select(l => l.Split('\t'));

    private static List<Growth> GrowthRows(ITree working, string ratchet) =>
        Rows(working.Read(GrowthFile))
            .Where(r => r[0] == ratchet)
            .Select(r => r.Length >= 5 && !string.IsNullOrWhiteSpace(r[4])
                ? new Growth(r[1], Number(r[2]), Number(r[3]))
                : throw new InvalidOperationException($"{GrowthFile}: \"{string.Join('\t', r)}\" needs ratchet, key, from, to, why"))
            .ToList();

    private static int Number(string text) => int.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture);

    private static string? BaseCommit(string root)
    {
        var named = Environment.GetEnvironmentVariable(BaseVariable);
        if (string.Equals(named, "none", StringComparison.OrdinalIgnoreCase)) return null;
        if (!string.IsNullOrWhiteSpace(named))
        {
            return Git(root, "rev-parse", "--verify", "--quiet", named + "^{commit}")
                   ?? throw new InvalidOperationException(
                       $"{BaseVariable}={named} is not a commit of this clone (a shallow checkout needs fetch-depth 2 for HEAD^1).");
        }

        foreach (var main in new[] { "origin/main", "upstream/main", "main" })
        {
            if (Git(root, "merge-base", "HEAD", main) is { } found) return found;
        }

        throw new InvalidOperationException(
            "The counts that only fall are compared with main, and this clone has no origin/main, upstream/main or main " +
            $"to compare with. Run \"git fetch origin main\", or set {BaseVariable} to a commit (or to \"none\" for a tree with no history).");
    }

    /// <summary>The trimmed output of a git command, or null when it fails.</summary>
    private static string? Git(string root, params string[] arguments)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("core.quotePath=false");
        foreach (var argument in arguments) start.ArgumentList.Add(argument);

        using var process = Process.Start(start) ?? throw new InvalidOperationException("git did not start");
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode == 0 ? output.Trim() : null;
    }

    /// <summary>The checkout containing the running tests and their generated tables.</summary>
    public static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found above the test binaries");
    }

    private sealed class WorkingTree(string root) : ITree
    {
        public byte[] ReadBytes(string path) => File.ReadAllBytes(Path.Combine(root, path));

        public string? Read(string path)
        {
            var full = Path.Combine(root, path);
            return File.Exists(full) ? File.ReadAllText(full) : null;
        }

        public IReadOnlyList<string> Files(string folder)
        {
            var full = Path.Combine(root, folder);
            if (!Directory.Exists(full)) return [];
            return Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
                .Where(f => !f.Contains("/obj/", StringComparison.Ordinal) && !f.Contains("/bin/", StringComparison.Ordinal))
                .Order(StringComparer.Ordinal)
                .ToList();
        }
    }

    private sealed class CommittedTree(string root, string commit) : ITree
    {
        public byte[] ReadBytes(string path)
        {
            var start = new ProcessStartInfo("git")
            {
                WorkingDirectory = root, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
                ArgumentList = { "show", $"{commit}:{path}" },
            };
            using var process = Process.Start(start) ?? throw new InvalidOperationException("git did not start");
            using var bytes = new MemoryStream();
            process.StandardOutput.BaseStream.CopyTo(bytes);
            process.WaitForExit();
            if (process.ExitCode != 0) throw new IOException($"Cannot read {path} at {commit}.");
            return bytes.ToArray();
        }

        public string? Read(string path) => Git(root, "show", $"{commit}:{path}");

        public IReadOnlyList<string> MatchingFiles(string folder, string pattern) =>
            (Git(root, "grep", "-l", "-E", "-e", pattern, commit, "--", folder) ?? string.Empty)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(path => path[(commit.Length + 1)..]).ToList();

        public IReadOnlyList<string> Files(string folder) =>
            (Git(root, "ls-tree", "-r", "--name-only", commit, "--", folder) ?? string.Empty)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();

        public IReadOnlyList<string> FilesContaining(string folder, string extension, string literal) =>
            [.. (Git(root, "grep", "-l", "-F", "-e", literal, commit, "--", $":(glob){folder}/**/*{extension}") ?? string.Empty)
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(line => line[(commit.Length + 1)..])];
    }
}
