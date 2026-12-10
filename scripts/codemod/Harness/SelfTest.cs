using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Majik.Codemod;

/// <summary>
/// The harness's own tests (CI runs <c>--self-test</c>). Every rewrite has a
/// folder under <c>fixtures/</c>:
/// <list type="bullet">
/// <item><c>_stubs.cs.fixture</c> the types the cases bind against (the engine's names, no engine);</item>
/// <item><c>&lt;case&gt;.before.cs.fixture</c> and <c>&lt;case&gt;.after.cs.fixture</c> the source and what the rewrite must make of it
/// (the same text when the case is one it must leave);</item>
/// <item><c>&lt;case&gt;.skips.txt</c> one line per site it must report as skipped: a part of the reason.</item>
/// </list>
/// Each case is run twice, as written and with CRLF line endings and a byte order mark, and a second
/// run over the result must change nothing. A rewrite needs at least one case that changes and one that skips.
/// The runner's own behaviour (limit, overlaps, invalid output, globs, dry run) is tested with throwaway rewrites.
/// </summary>
public static class SelfTest
{
    public static int Run(IReadOnlyList<Rewrite> registry, TextWriter output)
    {
        var failures = new List<string>();
        var passed = 0;
        var temp = Path.Combine(Path.GetTempPath(), "codemod-selftest-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(temp);
        try
        {
            var fixtures = FindFixtures();
            foreach (var rewrite in registry)
            {
                var folder = Path.Combine(fixtures, rewrite.Name);
                if (!Directory.Exists(folder))
                {
                    failures.Add($"{rewrite.Name}: no fixtures folder {folder}");
                    continue;
                }
                var (ok, bad) = RunFixtures(rewrite, folder, temp, output);
                passed += ok;
                failures.AddRange(bad);
            }

            var (okRunner, badRunner) = RunnerTests(temp, output);
            passed += okRunner;
            failures.AddRange(badRunner);
        }
        finally
        {
            try { Directory.Delete(temp, recursive: true); } catch (IOException) { }
        }

        output.WriteLine();
        foreach (var f in failures) output.WriteLine($"FAIL {f}");
        output.WriteLine($"self-test: {passed} passed, {failures.Count} failed");
        return failures.Count == 0 ? 0 : 1;
    }

    private static string FindFixtures()
    {
        for (var dir = AppContext.BaseDirectory; dir is not null; dir = Path.GetDirectoryName(dir))
        {
            var candidate = Path.Combine(dir, "scripts", "codemod", "fixtures");
            if (Directory.Exists(candidate)) return candidate;
            candidate = Path.Combine(dir, "fixtures");
            if (File.Exists(Path.Combine(dir, "codemod.csproj")) && Directory.Exists(candidate)) return candidate;
        }
        throw new UsageException("cannot find scripts/codemod/fixtures from " + AppContext.BaseDirectory);
    }

    // ---- fixtures ----------------------------------------------------------

    private static (int Passed, List<string> Failures) RunFixtures(Rewrite rewrite, string folder, string temp, TextWriter output)
    {
        var failures = new List<string>();
        var passed = 0;
        var stubsPath = Path.Combine(folder, "_stubs.cs.fixture");
        var stubs = File.Exists(stubsPath) ? File.ReadAllText(stubsPath) : "";
        var cases = Directory.GetFiles(folder, "*.before.cs.fixture").Select(f => Path.GetFileName(f)[..^".before.cs.fixture".Length]).Order(StringComparer.Ordinal).ToList();
        var changing = 0;
        var skipping = 0;

        foreach (var name in cases)
        {
            var before = File.ReadAllText(Path.Combine(folder, name + ".before.cs.fixture")).Replace("\r\n", "\n", StringComparison.Ordinal);
            var afterPath = Path.Combine(folder, name + ".after.cs.fixture");
            if (!File.Exists(afterPath)) { failures.Add($"{rewrite.Name}/{name}: no .after.cs.fixture"); continue; }
            var after = File.ReadAllText(afterPath).Replace("\r\n", "\n", StringComparison.Ordinal);
            var skipsPath = Path.Combine(folder, name + ".skips.txt");
            var skips = File.Exists(skipsPath) ? File.ReadAllLines(skipsPath).Where(l => l.Trim().Length > 0).ToList() : [];
            if (before != after) changing++;
            if (skips.Count > 0) skipping++;

            foreach (var (label, eol, bom) in new[] { ("LF", "\n", false), ("CRLF+BOM", "\r\n", true) })
            {
                var problems = CheckCase(rewrite, stubs, before, after, skips, eol, bom, temp);
                if (problems.Count == 0) { passed++; output.WriteLine($"ok   {rewrite.Name}/{name} [{label}]"); }
                else foreach (var p in problems) failures.Add($"{rewrite.Name}/{name} [{label}]: {p}");
            }
        }

        if (changing == 0) failures.Add($"{rewrite.Name}: no fixture case changes anything");
        if (skipping == 0) failures.Add($"{rewrite.Name}: no fixture case has a site it must skip");
        return (passed, failures);
    }

    private static List<string> CheckCase(Rewrite rewrite, string stubs, string before, string after, List<string> skips, string eol, bool bom, string temp)
    {
        var problems = new List<string>();
        byte[] Encode(string text) => new UTF8Encoding(bom).GetPreamble().Concat(new UTF8Encoding(false).GetBytes(text.Replace("\n", eol, StringComparison.Ordinal))).ToArray();

        var dir = Path.Combine(temp, Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "Stubs.cs"), stubs);
        var target = Path.Combine(dir, "Target.cs");
        File.WriteAllBytes(target, Encode(before));
        RunReport Go(bool dryRun) => Runner.Execute(new RunOptions { RewriteName = rewrite.Name, Paths = [target], Project = dir, BaseDir = dir, DryRun = dryRun }, [rewrite]);

        // A dry run writes nothing.
        var dry = Go(dryRun: true);
        if (!File.ReadAllBytes(target).SequenceEqual(Encode(before))) problems.Add("a dry run changed the file");

        var report = Go(dryRun: false);
        problems.AddRange(report.Errors.Select(e => "error: " + e));
        if (!File.ReadAllBytes(target).SequenceEqual(Encode(after)))
            problems.Add("the result is not the .after fixture (line endings and byte order mark included):\n" + File.ReadAllText(target).Replace("\r\n", "\n", StringComparison.Ordinal));
        if (dry.Rewritten != report.Rewritten) problems.Add($"a dry run found {dry.Rewritten} rewrites, the run {report.Rewritten}");
        if ((before != after) != (report.Rewritten > 0)) problems.Add($"{report.Rewritten} site(s) rewritten, but the fixture {(before != after ? "changes" : "does not change")}");

        var notes = report.Sites.Where(s => s.Outcome == SiteOutcome.Skipped).Select(s => s.Note).ToList();
        if (notes.Count != skips.Count) problems.Add($"{notes.Count} site(s) skipped ({string.Join(" | ", notes)}), the fixture lists {skips.Count}");
        else
            for (var i = 0; i < skips.Count; i++)
                if (!notes[i].Contains(skips[i].Trim(), StringComparison.Ordinal)) problems.Add($"skip {i + 1}: '{notes[i]}' does not contain '{skips[i].Trim()}'");

        // Idempotence: nothing is left that it would rewrite, and nothing is touched.
        var written = File.ReadAllBytes(target);
        var again = Go(dryRun: false);
        if (again.Rewritten != 0 || again.Changes.Count != 0) problems.Add($"a second run rewrote {again.Rewritten} site(s) (not idempotent)");
        if (!File.ReadAllBytes(target).SequenceEqual(written)) problems.Add("a second run changed the file");
        return problems;
    }

    // ---- the runner ----------------------------------------------------------

    /// <summary>Replaces every identifier <c>Foo</c> by <c>Bar</c>; <c>Mode</c> changes what else it does.</summary>
    private sealed class Rename(string mode) : Rewrite
    {
        public override string Name => "test-rename";
        public override string Description => "test only";

        public override void Visit(FileContext file)
        {
            foreach (var id in file.Root.DescendantNodes().OfType<IdentifierNameSyntax>().Where(i => i.Identifier.Text == "Foo"))
                switch (mode)
                {
                    case "overlap": // two sites over the same text
                        file.Rewritten(id, "first", FileContext.Replace(id, "Bar"));
                        file.Rewritten(id, "second", FileContext.Replace(id, "Baz"));
                        break;
                    case "broken": // invalid syntax out
                        file.Rewritten(id, "broken", FileContext.Replace(id, "Bar("));
                        break;
                    case "lines": // text with a line break takes the file's line ending
                        file.Rewritten(id, "lines", FileContext.Replace(id, "Bar\n    .Baz"));
                        break;
                    default:
                        file.Rewritten(id, "rename", FileContext.Replace(id, "Bar"));
                        break;
                }
        }
    }

    private static (int, List<string>) RunnerTests(string temp, TextWriter output)
    {
        var failures = new List<string>();
        var passed = 0;
        void Check(string what, bool ok, string detail = "")
        {
            if (ok) { passed++; output.WriteLine($"ok   runner: {what}"); }
            else failures.Add($"runner: {what} {detail}".TrimEnd());
        }

        string Tree(params (string Path, string Text)[] files)
        {
            var dir = Path.Combine(temp, "r" + Guid.NewGuid().ToString("N")[..8]);
            foreach (var (path, text) in files)
            {
                var full = Path.Combine(dir, path);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, text);
            }
            return dir;
        }
        RunReport Go(string dir, string mode, string[] paths, int? limit = null, bool dry = false, string[]? exclude = null) =>
            Runner.Execute(new RunOptions { RewriteName = "test-rename", Paths = paths, Exclude = exclude ?? [], Project = dir, BaseDir = dir, Limit = limit, DryRun = dry }, [new Rename(mode)]);

        const string three = "class C { void M() { Foo(); Foo(); Foo(); } void Foo() { } }\n";
        // `Foo(); Foo(); Foo();` and the declaration `void Foo()` is no IdentifierName: three sites.

        var d1 = Tree(("A.cs", three));
        var limited = Go(d1, "", ["A.cs"], limit: 2);
        Check("--limit rewrites that many sites and lists the rest", limited.Rewritten == 2 && limited.Skipped == 1
            && limited.Sites.Any(s => s.Note == "left by --limit") && File.ReadAllText(Path.Combine(d1, "A.cs")).Split("Bar").Length == 3);

        var d2 = Tree(("A.cs", three));
        var overlap = Go(d2, "overlap", ["A.cs"]);
        Check("a site whose edit overlaps an accepted one is skipped, not half applied",
            overlap.Rewritten == 3 && overlap.Skipped == 3 && overlap.Sites.Count(s => s.Note.StartsWith("overlaps", StringComparison.Ordinal)) == 3
            && File.ReadAllText(Path.Combine(d2, "A.cs")).Contains("Baz", StringComparison.Ordinal) == false);

        var d3 = Tree(("A.cs", three));
        var broken = Go(d3, "broken", ["A.cs"]);
        Check("output that does not parse is not written", broken.Errors.Count == 1 && broken.Rewritten == 0 && File.ReadAllText(Path.Combine(d3, "A.cs")) == three);

        var d4 = Tree(("A.cs", "class C { void M() { Foo(); } void Foo() { } }\r\n"));
        Go(d4, "lines", ["A.cs"]);
        Check("replacement text with a line break takes the file's line ending", !File.ReadAllText(Path.Combine(d4, "A.cs")).Replace("\r\n", "").Contains('\n'));

        var d5 = Tree(("a/x.cs", three), ("a/b/y.cs", three), ("c/z.cs", three), ("a/obj/g.cs", three), ("a/bin/h.cs", three));
        var folder = Go(d5, "", ["a"], dry: true);
        Check("a folder takes its sources below it and skips bin and obj", folder.FilesScanned == 2, $"scanned {folder.FilesScanned}");
        var glob = Go(d5, "", ["a/**/*.cs"], dry: true);
        Check("a ** glob", glob.FilesScanned == 2, $"scanned {glob.FilesScanned}");
        var starred = Go(d5, "", ["*/x.cs", "c/z.cs"], dry: true);
        Check("a * glob and a file, each once", starred.FilesScanned == 2, $"scanned {starred.FilesScanned}");
        var excluding = Go(d5, "", ["a", "c"], dry: true, exclude: ["a/b", "nothing/here.cs"]);
        Check("--exclude leaves a folder out (and a path that is not there is no error)", excluding.FilesScanned == 2, $"scanned {excluding.FilesScanned}");
        var excludingFile = Go(d5, "", ["a", "c"], dry: true, exclude: ["a/x.cs", "a/b/*.cs"]);
        Check("--exclude takes a file and a glob", excludingFile.FilesScanned == 1, $"scanned {excludingFile.FilesScanned}");
        var twice = Go(d5, "", ["a", "a/x.cs"], dry: true);
        Check("a file named twice is rewritten once", twice.FilesScanned == 2, $"scanned {twice.FilesScanned}");

        var d6 = Tree(("A.cs", "class C { void M( { Foo(); } }\n"));
        var syntax = Go(d6, "", ["A.cs"]);
        Check("a file that does not parse is reported and left alone", syntax.Errors.Count == 1 && syntax.Rewritten == 0);

        var d7 = Tree(("A.cs", three));
        var threw = false;
        try { Go(d7, "", ["nothing/**/*.cs"]); } catch (UsageException) { threw = true; }
        Check("a path that matches nothing is a usage error", threw);
        return (passed, failures);
    }
}
