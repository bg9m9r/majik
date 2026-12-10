using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Majik.Codemod;

/// <summary>What one run was asked to do.</summary>
public sealed class RunOptions
{
    public required string RewriteName { get; init; }

    /// <summary>Files, folders or globs (<c>*</c>, <c>**</c>, <c>?</c>) of the sources to rewrite.</summary>
    public required IReadOnlyList<string> Paths { get; init; }

    /// <summary>The folder of the project whose sources make the compilation; found from each path when null.</summary>
    public string? Project { get; init; }

    /// <summary>Assemblies to reference besides the runtime and the project's own build output.</summary>
    public IReadOnlyList<string> References { get; init; } = [];

    /// <summary>Files, folders or globs left out of <see cref="Paths"/> (a file another pull request is changing, say).</summary>
    public IReadOnlyList<string> Exclude { get; init; } = [];

    public bool DryRun { get; init; }

    /// <summary>Stop after this many rewritten sites; the rest are listed as left.</summary>
    public int? Limit { get; init; }

    /// <summary>The folder paths are relative to and reports are written against; the current folder when null.</summary>
    public string? BaseDir { get; init; }
}

/// <summary>A changed file: what was there, what is written (or would be).</summary>
public sealed record FileChange(string File, string Before, string After, int Sites, bool Bom);

/// <summary>The outcome of a run.</summary>
public sealed class RunReport
{
    public required string Rewrite { get; init; }
    public bool DryRun { get; init; }
    public int FilesScanned { get; set; }
    public int FilesVisited { get; set; }
    public List<SiteRecord> Sites { get; } = [];
    public List<FileChange> Changes { get; } = [];

    /// <summary>Things that stop a file from being written: the rewrite produced invalid syntax, a file would not parse.</summary>
    public List<string> Errors { get; } = [];

    public int Found => Sites.Count;
    public int Rewritten => Sites.Count(s => s.Outcome == SiteOutcome.Rewritten);
    public int Skipped => Sites.Count(s => s.Outcome == SiteOutcome.Skipped);
}

/// <summary>
/// Loads the sources of a project into one compilation (a real semantic model,
/// no MSBuild), shows each rewrite the files under the chosen paths, applies
/// the edits it accepts as text edits and writes the files back as they were
/// encoded: byte order mark and line endings kept.
/// </summary>
public static class Runner
{
    private static readonly string[] SkippedFolders = ["bin", "obj", ".git", "node_modules", ".vs"];
    private static readonly Lazy<IReadOnlyList<MetadataReference>> RuntimeReferences = new(LoadRuntimeReferences);

    public static RunReport Execute(RunOptions options, IReadOnlyList<Rewrite> registry)
    {
        var rewrite = registry.FirstOrDefault(r => r.Name == options.RewriteName)
            ?? throw new UsageException($"no rewrite named '{options.RewriteName}'; --list shows them");
        var baseDir = Path.GetFullPath(options.BaseDir ?? Directory.GetCurrentDirectory());
        var report = new RunReport { Rewrite = rewrite.Name, DryRun = options.DryRun };

        var excluded = ResolveTargets(options.Exclude, baseDir, mustMatch: false).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var targets = ResolveTargets(options.Paths, baseDir).Where(f => !excluded.Contains(f)).ToList();
        if (targets.Count == 0) throw new UsageException("--path matched no .cs file (after --exclude)");

        var byProject = targets
            .GroupBy(f => options.Project is { } p ? Path.GetFullPath(p, baseDir) : ProjectDirOf(f), StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.Ordinal);
        var rewritten = 0;
        foreach (var project in byProject)
        {
            var root = RepoRootOf(project.Key) ?? project.Key;
            var load = LoadProject(project.Key, options.References);
            foreach (var file in project.OrderBy(f => f, StringComparer.Ordinal))
            {
                report.FilesScanned++;
                var relative = Relative(root, file);
                var bytes = File.ReadAllBytes(file);
                var bom = bytes is [0xEF, 0xBB, 0xBF, ..];
                var text = new UTF8Encoding(false).GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
                if (!rewrite.MayApplyTo(text)) continue;
                report.FilesVisited++;

                if (!load.Trees.TryGetValue(Path.GetFullPath(file), out var tree))
                {
                    report.Errors.Add($"{relative}: not in the project's compilation (is it under {project.Key}?)");
                    continue;
                }
                var before = tree.GetDiagnostics().Count(d => d.Severity == DiagnosticSeverity.Error);
                if (before > 0)
                {
                    report.Errors.Add($"{relative}: {before} syntax error(s) before the rewrite; file left alone");
                    continue;
                }

                var eol = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
                var context = new FileContext(relative, tree, eol, () => load.Compilation.GetSemanticModel(tree));
                rewrite.Visit(context);

                var accepted = new List<Edit>();
                var sites = 0;
                foreach (var (site, edits) in context.Sites)
                {
                    if (site.Outcome == SiteOutcome.Skipped)
                    {
                        report.Sites.Add(site);
                        continue;
                    }
                    if (options.Limit is { } limit && rewritten >= limit)
                    {
                        report.Sites.Add(site with { Outcome = SiteOutcome.Skipped, Note = "left by --limit" });
                        continue;
                    }
                    var fresh = edits.Where(e => !accepted.Contains(e)).ToList();
                    if (fresh.Any(e => accepted.Any(a => Conflict(a, e))) || fresh.Any(e => fresh.Any(o => Conflict(o, e))))
                    {
                        report.Sites.Add(site with { Outcome = SiteOutcome.Skipped, Note = "overlaps another edit of this run; run again" });
                        continue;
                    }
                    accepted.AddRange(fresh);
                    rewritten++;
                    sites++;
                    report.Sites.Add(site);
                }
                if (accepted.Count == 0) continue;

                var after = Apply(text, accepted, eol);
                var broken = CSharpSyntaxTree.ParseText(after, (CSharpParseOptions)tree.Options).GetDiagnostics().Count(d => d.Severity == DiagnosticSeverity.Error);
                if (broken > 0)
                {
                    report.Errors.Add($"{relative}: the rewrite produced {broken} syntax error(s); file not written");
                    // Its sites were not rewritten after all.
                    for (var i = 0; i < report.Sites.Count; i++)
                        if (report.Sites[i].File == relative && report.Sites[i].Outcome == SiteOutcome.Rewritten)
                            report.Sites[i] = report.Sites[i] with { Outcome = SiteOutcome.Skipped, Note = "rewrite produced invalid syntax" };
                    continue;
                }
                report.Changes.Add(new FileChange(relative, text, after, sites, bom));
                if (!options.DryRun) File.WriteAllBytes(file, new UTF8Encoding(bom).GetPreamble().Concat(new UTF8Encoding(false).GetBytes(after)).ToArray());
            }
        }
        return report;
    }

    /// <summary>Applies non-overlapping edits from the last to the first; text with line breaks takes the file's line ending.</summary>
    internal static string Apply(string text, IEnumerable<Edit> edits, string eol)
    {
        var builder = new StringBuilder(text);
        foreach (var edit in edits.OrderByDescending(e => e.Span.Start).ThenByDescending(e => e.Span.End))
        {
            var replacement = edit.Text.Replace("\r\n", "\n", StringComparison.Ordinal);
            if (eol != "\n") replacement = replacement.Replace("\n", eol, StringComparison.Ordinal);
            builder.Remove(edit.Span.Start, edit.Span.Length).Insert(edit.Span.Start, replacement);
        }
        return builder.ToString();
    }

    /// <summary>Two different edits that touch the same text, or start at the same place (their order would be a guess).</summary>
    private static bool Conflict(Edit a, Edit b) => a != b && (a.Span.OverlapsWith(b.Span) || a.Span.Start == b.Span.Start);

    // ---- paths -------------------------------------------------------------

    private static IEnumerable<string> ResolveTargets(IEnumerable<string> paths, string baseDir, bool mustMatch = true)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in paths)
        {
            var path = Path.GetFullPath(raw, baseDir);
            IEnumerable<string> found;
            if (File.Exists(path)) found = [path];
            else if (Directory.Exists(path)) found = SourceFiles(path);
            else if (raw.AsSpan().IndexOfAny('*', '?') >= 0) found = Glob(raw, baseDir);
            else if (mustMatch) throw new UsageException($"--path '{raw}' is not a file, a folder or a glob");
            else continue;
            foreach (var f in found)
                if (seen.Add(Path.GetFullPath(f))) yield return Path.GetFullPath(f);
        }
    }

    private static IEnumerable<string> Glob(string pattern, string baseDir)
    {
        var normalized = pattern.Replace('\\', '/');
        var absolute = Path.IsPathRooted(pattern) ? normalized : baseDir.Replace('\\', '/').TrimEnd('/') + "/" + normalized;
        // The folder to walk is what comes before the first wildcard segment.
        var literal = absolute.Split('/').TakeWhile(s => s.IndexOfAny(['*', '?']) < 0).ToArray();
        var rootDir = string.Join('/', literal);
        if (rootDir.Length == 0 || !Directory.Exists(rootDir)) yield break;
        var regex = GlobRegex(absolute);
        foreach (var f in SourceFiles(rootDir))
            if (regex.IsMatch(f.Replace('\\', '/'))) yield return f;
    }

    /// <summary><c>**/</c> any folders (or none), <c>*</c> within one name, <c>?</c> one character.</summary>
    internal static Regex GlobRegex(string pattern)
    {
        var sb = new StringBuilder("^");
        for (var i = 0; i < pattern.Length; i++)
        {
            if (string.CompareOrdinal(pattern, i, "**/", 0, 3) == 0) { sb.Append("(?:.*/)?"); i += 2; }
            else if (string.CompareOrdinal(pattern, i, "**", 0, 2) == 0) { sb.Append(".*"); i += 1; }
            else if (pattern[i] == '*') sb.Append("[^/]*");
            else if (pattern[i] == '?') sb.Append("[^/]");
            else sb.Append(Regex.Escape(pattern[i].ToString()));
        }
        return new Regex(sb.Append('$').ToString(), RegexOptions.IgnoreCase);
    }

    /// <summary>Every .cs file under a folder, in order, outside bin, obj and other projects' folders.</summary>
    internal static IEnumerable<string> SourceFiles(string dir, bool skipNestedProjects = false)
    {
        foreach (var file in Directory.EnumerateFiles(dir, "*.cs").Order(StringComparer.Ordinal)) yield return file;
        foreach (var sub in Directory.EnumerateDirectories(dir).Order(StringComparer.Ordinal))
        {
            if (SkippedFolders.Contains(Path.GetFileName(sub), StringComparer.OrdinalIgnoreCase)) continue;
            if (skipNestedProjects && Directory.EnumerateFiles(sub, "*.csproj").Any()) continue;
            foreach (var file in SourceFiles(sub, skipNestedProjects)) yield return file;
        }
    }

    private static string ProjectDirOf(string file)
    {
        for (var dir = Path.GetDirectoryName(file); dir is not null; dir = Path.GetDirectoryName(dir))
            if (Directory.EnumerateFiles(dir, "*.csproj").Any()) return dir;
        throw new UsageException($"{file} has no .csproj above it; pass --project <folder of the sources to compile>");
    }

    private static string? RepoRootOf(string dir)
    {
        for (var d = dir; d is not null; d = Path.GetDirectoryName(d))
            if (Directory.Exists(Path.Combine(d, ".git")) || File.Exists(Path.Combine(d, ".git")) || File.Exists(Path.Combine(d, "Majik.sln")))
                return d;
        return null;
    }

    private static string Relative(string root, string file) => Path.GetRelativePath(root, file).Replace('\\', '/');

    // ---- the compilation -----------------------------------------------------

    private sealed record Loaded(CSharpCompilation Compilation, Dictionary<string, SyntaxTree> Trees);

    private static Loaded LoadProject(string projectDir, IReadOnlyList<string> references)
    {
        var options = new CSharpParseOptions(LanguageVersion.Preview);
        var trees = new ConcurrentDictionary<string, SyntaxTree>(StringComparer.OrdinalIgnoreCase);
        Parallel.ForEach(SourceFiles(projectDir, skipNestedProjects: true), file =>
        {
            var bytes = File.ReadAllBytes(file);
            var text = SourceText.From(bytes, bytes.Length, new UTF8Encoding(false), canBeEmbedded: false);
            trees[Path.GetFullPath(file)] = CSharpSyntaxTree.ParseText(text, options, file);
        });

        // The SDK's implicit usings (ImplicitUsings is enabled in Directory.Build.props).
        var implicitUsings = CSharpSyntaxTree.ParseText(
            "global using System; global using System.Collections.Generic; global using System.IO; global using System.Linq;\n" +
            "global using System.Net.Http; global using System.Threading; global using System.Threading.Tasks;\n", options, "ImplicitUsings.g.cs");

        var refs = new List<MetadataReference>(RuntimeReferences.Value);
        var runtimeNames = new HashSet<string>(refs.OfType<PortableExecutableReference>().Select(r => Path.GetFileName(r.FilePath)!), StringComparer.OrdinalIgnoreCase);
        var own = Path.GetFileName(projectDir.TrimEnd('/', '\\')) + ".dll";
        foreach (var dll in references.Concat(BuildOutputOf(projectDir)))
        {
            var name = Path.GetFileName(dll);
            if (runtimeNames.Contains(name) || string.Equals(name, own, StringComparison.OrdinalIgnoreCase)) continue;
            if (runtimeNames.Add(name)) refs.Add(MetadataReference.CreateFromFile(dll));
        }

        var compilation = CSharpCompilation.Create(
            Path.GetFileName(projectDir.TrimEnd('/', '\\')),
            trees.Values.Append(implicitUsings),
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable, allowUnsafe: true));
        return new Loaded(compilation, new Dictionary<string, SyntaxTree>(trees, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>The assemblies a project's own build left (its packages and project references), if it was built.</summary>
    private static IEnumerable<string> BuildOutputOf(string projectDir)
    {
        foreach (var configuration in new[] { "Release", "Debug" })
        {
            var bin = Path.Combine(projectDir, "bin", configuration);
            if (!Directory.Exists(bin)) continue;
            var framework = Directory.EnumerateDirectories(bin, "net*").OrderDescending(StringComparer.Ordinal).FirstOrDefault();
            if (framework is null) continue;
            return Directory.EnumerateFiles(framework, "*.dll");
        }
        return [];
    }

    private static IReadOnlyList<MetadataReference> LoadRuntimeReferences() =>
        ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
            .ToList();
}

/// <summary>A wrong command line or a missing input: exit code 2, no stack trace.</summary>
public sealed class UsageException(string message) : Exception(message);
