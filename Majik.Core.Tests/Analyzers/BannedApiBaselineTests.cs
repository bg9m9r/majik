using FluentAssertions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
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
        ["Permanent.Tap()"] = 121,
        ["Permanent.Untap()"] = 35,
        // Printed power and toughness
        ["Creature.BasePower"] = 29,
        ["Creature.BaseToughness"] = 21,
        // Printed types
        ["ICard.HasType(CardType)"] = 1103,
        ["Card.HasType(CardType)"] = 551,
        ["ICard.HasSubtype(CardSubtype)"] = 218,
        ["Card.HasSubtype(CardSubtype)"] = 135,
        ["ICard.CardTypes"] = 12,
        ["Card.CardTypes"] = 3,
        ["Card.PrintedCardTypes"] = 3,
        ["ICard.Subtypes"] = 6,
        ["Card.Subtypes"] = 26,
        ["Card.PrintedSubtypes"] = 6,
        // Class type tests
        ["class test: Creature"] = 525,
        ["class test: Planeswalker"] = 46,
        ["class test: Land"] = 50,
        ["class test: Enchantment"] = 17,
        ["class test: Artifact"] = 10,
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
