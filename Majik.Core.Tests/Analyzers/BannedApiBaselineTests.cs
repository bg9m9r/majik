using FluentAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System.Text.RegularExpressions;
using Xunit;

namespace Majik.Core.Tests.Analyzers;

/// <summary>
/// #4467 — the ratchet. The build already fails when a file uses a banned member
/// more often than its project's BannedApiBaseline.tsv allows; these tests fail
/// when the baseline itself grows, and when a ban stops naming a real member.
/// </summary>
public sealed class BannedApiBaselineTests
{
    private static readonly string[] Projects = { "Majik.Core", "Majik.Core.Api" };

    /// <summary>
    /// Uses per banned symbol across the engine projects. Lower a number when a
    /// change removes uses; never raise one. A newly banned member adds a line.
    /// </summary>
    private static readonly Dictionary<string, int> Ceilings = new()
    {
        // Counters
        ["CounterCollection.Add(CounterType, int)"] = 89,
        ["CounterCollection.Clear()"] = 3,
        ["CounterCollection.Remove(CounterType, int)"] = 34,
        ["Fx.PlaceCounter(Permanent, CounterType, int)"] = 28,
        // Damage
        ["Permanent.MarkDamage(int)"] = 2,
        // Life
        ["Player.GainLife(int)"] = 80,
        ["Player.LoseLife(int)"] = 102,
        ["Player.LifeTotal.set"] = 3,
        // Tap and untap
        ["Permanent.Tap()"] = 111,
        ["Permanent.Untap()"] = 35,
        // Printed power and toughness
        ["Creature.BasePower"] = 25,
        ["Creature.BaseToughness"] = 20,
        // Printed types
        ["ICard.HasType(CardType)"] = 1094,
        ["Card.HasType(CardType)"] = 549,
        ["ICard.HasSubtype(CardSubtype)"] = 217,
        ["Card.HasSubtype(CardSubtype)"] = 135,
        ["ICard.CardTypes"] = 13,
        ["Card.CardTypes"] = 2,
        ["Card.PrintedCardTypes"] = 3,
        ["ICard.Subtypes"] = 6,
        ["Card.Subtypes"] = 25,
        ["Card.PrintedSubtypes"] = 6,
        // Class type tests
        ["class test: Creature"] = 520,
        ["class test: Planeswalker"] = 19,
        ["class test: Land"] = 50,
        ["class test: Enchantment"] = 17,
        ["class test: Artifact"] = 10,
        // Object identity (CR 400.7, #4574): hold an ObjectRef instead
        ["Card.ZoneChangeCount"] = 25,
        ["ConditionalWeakTable keyed by a card"] = 34,
    };

    [Fact]
    public void Baseline_NeverGrows()
    {
        var grown = Projects
            .SelectMany(p => Rows(p, "BannedApiBaseline.tsv"))
            .GroupBy(r => r[0])
            .Select(g => (Symbol: g.Key, Uses: g.Sum(r => int.Parse(r[2]))))
            .Where(s => s.Uses > Ceilings.GetValueOrDefault(s.Symbol))
            .Select(s => $"{s.Symbol}: {s.Uses} uses, ceiling {Ceilings.GetValueOrDefault(s.Symbol)}");

        grown.Should().BeEmpty("the baseline only shrinks: use the replacement that BannedSymbols.txt names");
    }

    [Theory]
    [InlineData("Majik.Core")]
    [InlineData("Majik.Core.Api")]
    public void BaselineAndFunnelRows_NameRealFiles_OncePerSymbol(string project)
    {
        var baseline = Rows(project, "BannedApiBaseline.tsv").ToList();
        var funnels = Rows(project, "BannedApiFunnels.tsv").ToList();
        var rows = baseline.Concat(funnels).ToList();

        rows.Where(r => !File.Exists(Path.Combine(RepoRoot(), project, r[1]))).Select(r => r[1])
            .Should().BeEmpty("a row for a file that is gone must be removed");
        rows.GroupBy(r => (r[0], r[1])).Where(g => g.Count() > 1).Select(g => g.Key)
            .Should().BeEmpty("a symbol and file are listed once: baseline or funnel, not both");
        baseline.Where(r => int.Parse(r[2]) <= 0).Should().BeEmpty();
        funnels.Where(r => string.IsNullOrWhiteSpace(r[2])).Should().BeEmpty("a funnel says why");
    }

    /// <summary>BannedApiAnalyzers ignores an id that resolves to nothing, so a
    /// typo or a rename would lift the ban silently.</summary>
    [Fact]
    public void EveryBannedSymbol_ResolvesToAMember_AndSaysWhatToUse()
    {
        var core = MetadataReference.CreateFromFile(typeof(Majik.Core.Cards.Card).Assembly.Location);
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(p => !p.EndsWith("Majik.Core.dll", StringComparison.OrdinalIgnoreCase))
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
            .Append(core);
        var compilation = CSharpCompilation.Create(
            "ZzBannedSymbols",
            references: references,
            options: new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary, metadataImportOptions: MetadataImportOptions.All));

        var entries = File.ReadAllLines(Path.Combine(RepoRoot(), "Majik.Core.Analyzers", "BannedSymbols.txt"))
            .Where(l => l.Length > 0 && !l.StartsWith("//", StringComparison.Ordinal))
            .Select(l => l.Split(';', 2))
            .ToList();

        entries.Should().NotBeEmpty();
        entries.Where(e => DocumentationCommentId.GetSymbolsForDeclarationId(e[0], compilation).Length != 1)
            .Select(e => e[0])
            .Should().BeEmpty();
        entries.Where(e => e.Length < 2 || string.IsNullOrWhiteSpace(e[1])).Select(e => e[0])
            .Should().BeEmpty("the message names the funnel or layered read");
    }

    /// <summary>#4574 — MJKB03 finds its types by metadata name and reports
    /// nothing when one is missing, so a rename would lift the ban silently.</summary>
    [Fact]
    public void CardKeyedTableAnalyzer_TypesResolve()
    {
        var core = typeof(Majik.Core.Cards.Card).Assembly;
        Majik.Core.Analyzers.CardKeyedTableAnalyzer.CardTypes.Where(name => core.GetType(name) is null)
            .Should().BeEmpty("every card type MJKB03 checks a key against exists in Majik.Core");
        typeof(System.Runtime.CompilerServices.ConditionalWeakTable<,>).FullName
            .Should().Be(Majik.Core.Analyzers.CardKeyedTableAnalyzer.Table);
    }

    /// <summary>
    /// The baseline is the only way to allow a use. A <c>#pragma</c>, a
    /// <c>[SuppressMessage]</c>, a <c>NoWarn</c> or an editorconfig severity
    /// would silence a ban without a counted row; a file marked generated
    /// (<c>*.g.cs</c>, <c>&lt;auto-generated&gt;</c>) is not analysed at all;
    /// turning analyzers or warnings-as-errors off lifts every ban at once.
    /// </summary>
    [Fact]
    public void NoBanIsSilencedOutsideTheBaseline()
    {
        var root = RepoRoot();
        var ids = new Regex(@"RS0030|MJKB0\d|MJKSUP0\d");
        var bareDisable = new Regex(@"#pragma\s+warning\s+disable\s*(//.*)?$", RegexOptions.Multiline);
        var generated = new Regex(@"<auto-generated", RegexOptions.IgnoreCase);
        var switchedOff = new Regex(
            @"<(RunAnalyzers|RunAnalyzersDuringBuild|TreatWarningsAsErrors)>\s*false|<WarningsNotAsErrors>|<NoWarn>[^<]*(RS0030|MJKB)",
            RegexOptions.IgnoreCase);

        var engineFiles = Projects
            .SelectMany(p => Directory.EnumerateFiles(Path.Combine(root, p), "*", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .ToList();
        var rootConfig = Directory.EnumerateFiles(root)
            .Where(f => Path.GetFileName(f) is ".editorconfig" or "Directory.Build.props" or "Directory.Build.targets"
                        || f.EndsWith(".globalconfig", StringComparison.OrdinalIgnoreCase));

        var offenders = new List<string>();
        foreach (var file in engineFiles.Concat(rootConfig))
        {
            var name = Path.GetFileName(file);
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (name.EndsWith(".tsv", StringComparison.Ordinal) || name.EndsWith(".gz", StringComparison.Ordinal)) continue;
            if (Regex.IsMatch(name, @"\.(g|generated|designer|g\.i)\.cs$", RegexOptions.IgnoreCase))
            {
                offenders.Add($"{relative}: generated-code file name (not analysed)");
                continue;
            }

            if (!(name.EndsWith(".cs", StringComparison.Ordinal) || name.EndsWith("proj", StringComparison.Ordinal)
                  || name.EndsWith(".props", StringComparison.Ordinal) || name.EndsWith(".targets", StringComparison.Ordinal)
                  || name.EndsWith("config", StringComparison.Ordinal)))
            {
                continue;
            }

            var text = File.ReadAllText(file);
            if (ids.IsMatch(text)) offenders.Add($"{relative}: names a banned-API diagnostic id");
            if (name.EndsWith(".cs", StringComparison.Ordinal) && bareDisable.IsMatch(text))
                offenders.Add($"{relative}: #pragma warning disable with no id");
            if (name.EndsWith(".cs", StringComparison.Ordinal) && generated.IsMatch(text))
                offenders.Add($"{relative}: marked <auto-generated> (not analysed)");
            if (switchedOff.IsMatch(text)) offenders.Add($"{relative}: turns analyzers or warnings-as-errors off");
        }

        offenders.Should().BeEmpty(
            "a banned use is allowed only by a row in BannedApiBaseline.tsv or BannedApiFunnels.tsv; use the replacement the error names");
    }

    private static IEnumerable<string[]> Rows(string project, string file) =>
        File.ReadAllLines(Path.Combine(RepoRoot(), project, file))
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .Select(l => l.Split('\t'));

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found");
    }
}
