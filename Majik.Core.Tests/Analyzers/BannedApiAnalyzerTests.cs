using System.Collections.Immutable;
using FluentAssertions;
using Majik.Core.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace Majik.Core.Tests.Analyzers;

/// <summary>
/// #4467 — MJKB01, MJKB02 and the baseline suppressor on a small compilation
/// with stand-in engine types.
/// </summary>
public sealed class BannedApiAnalyzerTests
{
    private const string Engine = """
        namespace Majik.Core.Cards
        {
            public interface ICard { }
            public class Card : ICard { }
            public class Permanent : Card { }
            public class Creature : Permanent { }
        }
        namespace Majik.Core.Players
        {
            public class Player
            {
                public int LifeTotal { get; set; }
                public int PoisonCounters { get; set; }
            }
        }
        """;

    private const string File = "C:/zz/Project/Zz/Probe.cs";

    private const string TwoClassTests = """
        using Majik.Core.Cards;
        class Zz { bool A(Card c) => c is Creature; bool B(Card c) => c is Creature; }
        """;

    [Theory]
    [InlineData("bool M(Card c) => c is Creature;", 1)]
    [InlineData("object? M(Card c) => c as Creature;", 1)]
    [InlineData("bool M(Card c) => c is Creature x && x != null;", 1)]
    [InlineData("bool M(Card c) => c is Creature { };", 1)]
    [InlineData("bool M(object c) => c switch { Creature => true, _ => false };", 1)]
    [InlineData("object M(Card[] c) => c.OfType<Creature>();", 1)]
    // Not a question about the type: the value is already a Creature, or the
    // cast asserts it.
    [InlineData("bool M(Creature c) => c is { } x && x != null;", 0)]
    [InlineData("bool M(Creature? c) => c is Creature;", 0)]
    [InlineData("object M(Card c) => (Creature)c;", 0)]
    [InlineData("bool M(Card c) => c is Permanent;", 0)]
    public async Task ClassTypeTest(string member, int expected)
    {
        var diagnostics = await Run($"using System.Linq; using Majik.Core.Cards; class Zz {{ {member} }}");

        diagnostics.Where(d => d.Id == "MJKB01").Should().HaveCount(expected);
    }

    [Theory]
    [InlineData("void M(Player p) => p.LifeTotal = 3;", 1)]
    [InlineData("void M(Player p) => p.LifeTotal -= 3;", 1)]
    [InlineData("void M(Player p) => p.PoisonCounters++;", 1)]
    [InlineData("void M(Player p, Player q) => (p.LifeTotal, q.LifeTotal) = (1, 2);", 2)]
    [InlineData("int M(Player p) => p.LifeTotal + p.PoisonCounters;", 0)]
    [InlineData("void M(Player p, ref int x) => x = p.LifeTotal;", 0)]
    public async Task RawSetter(string member, int expected)
    {
        var diagnostics = await Run($"using Majik.Core.Players; class Zz {{ {member} }}");

        diagnostics.Where(d => d.Id == "MJKB02").Should().HaveCount(expected);
    }

    [Theory]
    [InlineData("static readonly ConditionalWeakTable<Card, object> T = new();", 1)]
    [InlineData("readonly ConditionalWeakTable<ICard, object> T = new();", 1)]
    [InlineData("static readonly ConditionalWeakTable<Creature, object> T = new();", 1)]
    [InlineData("ConditionalWeakTable<Permanent, object> T { get; } = new();", 1)]
    [InlineData("static readonly ConditionalWeakTable<Card, object> A = new(), B = new();", 2)]
    // Not keyed by a card.
    [InlineData("static readonly ConditionalWeakTable<object, Card> T = new();", 0)]
    [InlineData("static readonly ConditionalWeakTable<string, object> T = new();", 0)]
    [InlineData("static readonly System.Collections.Generic.Dictionary<Card, object> T = new();", 0)]
    public async Task CardKeyedTable(string member, int expected)
    {
        var diagnostics = await Run(
            $"using System.Runtime.CompilerServices; using Majik.Core.Cards; class Zz {{ {member} }}");

        diagnostics.Where(d => d.Id == "MJKB03").Should().HaveCount(expected);
    }

    [Fact]
    public async Task CardKeyedTable_IsCountedInTheBaseline()
    {
        const string source = """
            using System.Runtime.CompilerServices;
            using Majik.Core.Cards;
            class Zz { static readonly ConditionalWeakTable<Card, object> T = new(); }
            """;

        var silenced = await Run(source, baseline: "ConditionalWeakTable keyed by a card\tZz/Probe.cs\t1");
        var reported = await Run(source);

        silenced.Should().ContainSingle().Which.IsSuppressed.Should().BeTrue();
        reported.Should().ContainSingle().Which.IsSuppressed.Should().BeFalse();
    }

    [Fact]
    public async Task Baseline_SilencesUpToItsCount()
    {
        var diagnostics = await Run(TwoClassTests, baseline: "class test: Creature\tZz/Probe.cs\t2");

        diagnostics.Should().HaveCount(2).And.OnlyContain(d => d.IsSuppressed);
    }

    [Fact]
    public async Task Baseline_ReportsEveryUse_WhenThereIsOneMore()
    {
        var diagnostics = await Run(TwoClassTests, baseline: "class test: Creature\tZz/Probe.cs\t1");

        diagnostics.Should().HaveCount(2).And.OnlyContain(d => !d.IsSuppressed);
    }

    [Theory]
    [InlineData("class test: Creature\tOther.cs\t9")]
    [InlineData("class test: Land\tZz/Probe.cs\t9")]
    public async Task Baseline_IsPerSymbolAndFile(string row)
    {
        var diagnostics = await Run(TwoClassTests, baseline: row);

        diagnostics.Should().HaveCount(2).And.OnlyContain(d => !d.IsSuppressed);
    }

    [Fact]
    public async Task Funnel_IsNotCounted()
    {
        var diagnostics = await Run(TwoClassTests, funnels: "class test: Creature\tZz/Probe.cs\tthe funnel");

        diagnostics.Should().HaveCount(2).And.OnlyContain(d => d.IsSuppressed);
    }

    private static async Task<ImmutableArray<Diagnostic>> Run(string source, string baseline = "", string funnels = "")
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(p => Path.GetFileName(p).StartsWith("System.", StringComparison.Ordinal))
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p));
        var compilation = CSharpCompilation.Create(
            "ZzProbe",
            new[]
            {
                CSharpSyntaxTree.ParseText(Engine, path: "C:/zz/Project/Engine.cs"),
                CSharpSyntaxTree.ParseText(source, path: File),
            },
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Should().BeEmpty();

        var options = new CompilationWithAnalyzersOptions(
            new AnalyzerOptions(ImmutableArray.Create<AdditionalText>(
                new Text("C:/zz/Project/" + BannedApiBaselineSuppressor.BaselineFile, baseline),
                new Text("C:/zz/Project/" + BannedApiBaselineSuppressor.FunnelsFile, funnels))),
            onAnalyzerException: null,
            concurrentAnalysis: true,
            logAnalyzerExecutionTime: false,
            reportSuppressedDiagnostics: true);

        var diagnostics = await compilation
            .WithAnalyzers(
                ImmutableArray.Create<DiagnosticAnalyzer>(
                    new ClassTypeTestAnalyzer(), new RawSetterAnalyzer(), new CardKeyedTableAnalyzer(),
                    new BannedApiBaselineSuppressor()),
                options)
            .GetAllDiagnosticsAsync();

        diagnostics.Where(d => d.Id == "AD0001").Should().BeEmpty();
        return diagnostics.Where(d => d.Id.StartsWith("MJKB", StringComparison.Ordinal)).ToImmutableArray();
    }

    private sealed class Text(string path, string content) : AdditionalText
    {
        public override string Path => path;

        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(content);
    }
}
