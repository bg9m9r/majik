using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.Cards;

/// <summary>
/// #4182 / #4056 — "is it a creature" is decided by the object's CURRENT types
/// through the layers (CR 205.1b, 613.1d; CR 301.7b for an uncrewed Vehicle),
/// through <c>CreatureNow</c> / <c>Permanent.IsEffectivelyCreature()</c>,
/// never by the C# class. A <c>Land</c> animated until end of turn is a
/// creature; a Vehicle built on a <c>Creature</c> shell is not one until crewed.
///
/// <para>The scan: in <c>Majik.Core</c>, every <c>OfType&lt;Creature&gt;()</c>,
/// <c>is Creature</c>, <c>is not Creature</c>, <c>as Creature</c> and
/// <c>case Creature</c> / <c>Creature x =&gt;</c> switch arm outside comments.
/// (A <c>(Creature)</c> cast is not counted: factories cast what they built.)
/// Each is a question of creature-ness by class unless shown otherwise. The
/// sites still doing it are the per-file counts in
/// <c>creature-class-sites.tsv</c> next to this file, with the area they are
/// in. Shrink-only: lower or remove a count when a file is fixed, never add.
/// New code asks <c>CreatureNow.Is</c> / <c>CreatureNow.In</c>.</para>
/// </summary>
public sealed class CreatureByCurrentTypesGuardTests(ITestOutputHelper output)
{
    private static readonly Regex Site = new(
        @"OfType<Creature>\(\)|\bis not Creature\b|\bis Creature\b|\bas Creature\b|\bcase Creature\b|^\s*Creature \w+ =>",
        RegexOptions.Compiled);

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        dir.Should().NotBeNull("the tests run inside the repository");
        return dir!.FullName;
    }

    internal static Dictionary<string, int> Scan(string coreDir)
    {
        var byFile = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(coreDir, "*.cs", SearchOption.AllDirectories)
                     .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                              && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")))
        {
            var n = 0;
            foreach (var line in File.ReadLines(file))
            {
                var code = line;
                var comment = code.IndexOf("//", StringComparison.Ordinal);
                if (comment >= 0) code = code[..comment];
                n += Site.Matches(code).Count;
            }
            if (n > 0) byFile[Path.GetRelativePath(coreDir, file).Replace('\\', '/')] = n;
        }
        return byFile;
    }

    private static Dictionary<string, (int Sites, string Area)> Known(string root)
    {
        var known = new Dictionary<string, (int, string)>(StringComparer.Ordinal);
        var tsv = Path.Combine(root, "Majik.Core.Tests", "Cards", "creature-class-sites.tsv");
        foreach (var line in File.ReadLines(tsv))
        {
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var parts = line.Split('\t');
            known[parts[0]] = (int.Parse(parts[1]), parts[2]);
        }
        return known;
    }

    [Fact]
    public void NoNewCreatureByClassSites_AndTheListOnlyShrinks()
    {
        var root = Root();
        var found = Scan(Path.Combine(root, "Majik.Core"));
        var known = Known(root);

        var grown = found.Where(kv => !known.TryGetValue(kv.Key, out var k) || kv.Value > k.Sites)
            .Select(kv => $"{kv.Key}: {kv.Value} (listed {(known.TryGetValue(kv.Key, out var k) ? k.Sites : 0)})").ToList();
        var stale = known.Where(kv => !found.TryGetValue(kv.Key, out var n) || n < kv.Value.Sites)
            .Select(kv => $"{kv.Key}: listed {kv.Value.Sites}, found {(found.TryGetValue(kv.Key, out var n) ? n : 0)}").ToList();
        foreach (var g in grown) output.WriteLine($"NEW {g}");
        foreach (var s in stale) output.WriteLine($"FIXED {s}");

        grown.Should().BeEmpty("a creature is decided by its current types: use CreatureNow.Is / CreatureNow.In or Permanent.IsEffectivelyCreature(), not the C# class (#4182)");
        stale.Should().BeEmpty("a file got better: lower its count in creature-class-sites.tsv (shrink-only)");
    }

    [Fact]
    public void TheScan_IgnoresComments_AndCountsEachKind()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "A.cs"),
                "var a = cards.OfType<Creature>(); // is Creature\n"
                + "if (o is not Creature c) return;\n"
                + "var b = o as Creature;\n"
                + "// o is Creature\n"
                + "var d = (Creature)Build();\n");
            Scan(dir.FullName).Should().Equal(new Dictionary<string, int> { ["A.cs"] = 3 });
        }
        finally { dir.Delete(true); }
    }
}
