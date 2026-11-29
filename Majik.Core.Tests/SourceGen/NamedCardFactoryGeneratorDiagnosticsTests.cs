using System.Collections.Immutable;
using FluentAssertions;
using Majik.Core.SourceGen;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Majik.Core.Tests.SourceGen;

/// <summary>
/// The dispatch generator's diagnostics, run on a small compilation against
/// Majik.Core. MJK005 (#3654 stage 1): a factory that declares
/// <c>Create(CardBuildContext)</c> keeps exactly one live path, so any other
/// public <c>Create</c> the dispatcher cannot call is reported.
/// </summary>
public sealed class NamedCardFactoryGeneratorDiagnosticsTests
{
    private const string Usings = """
        using Majik.Core.CardData;
        using Majik.Core.CardData.Factories;
        using Majik.Core.Cards;
        using Majik.Core.Players;
        namespace Zz;
        """;

    [Fact]
    public void ContextFactory_WithAnotherPublicCreate_ReportsMjk005()
    {
        var diagnostics = Run(Usings + """

            [CardName("Zz Probe One")]
            public static class ZzProbeOneFactory
            {
                public static Creature Create(CardBuildContext ctx) => null!;
                public static Creature Create(Player owner, int power) => null!;
            }
            """);

        diagnostics.Should().ContainSingle(d => d.Id == "MJK005")
            .Which.GetMessage().Should().Contain("ZzProbeOneFactory").And.Contain("1 public Create");
    }

    [Fact]
    public void ContextFactory_WhoseOtherCreatesAreInternal_ReportsNothing()
    {
        var diagnostics = Run(Usings + """

            [CardName("Zz Probe Two")]
            public static class ZzProbeTwoFactory
            {
                public static Creature Create(CardBuildContext ctx) => null!;
                internal static Creature Create(Player owner, int power) => null!;
            }
            """);

        diagnostics.Should().NotContain(d => d.Id == "MJK005");
    }

    [Fact]
    public void FactoryWithoutContextCreate_ReportsNothing()
    {
        var diagnostics = Run(Usings + """

            [CardName("Zz Probe Three")]
            public static class ZzProbeThreeFactory
            {
                public static Creature Create(Player owner) => null!;
                public static Creature Create(Player owner, int power) => null!;
            }
            """);

        diagnostics.Should().NotContain(d => d.Id == "MJK005");
    }

    private static ImmutableArray<Diagnostic> Run(string source)
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Select(p => MetadataReference.CreateFromFile(p))
            .Append(MetadataReference.CreateFromFile(typeof(Majik.Core.Cards.Card).Assembly.Location));
        var compilation = CSharpCompilation.Create(
            "ZzGeneratorProbe",
            new[] { CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest)) },
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        CSharpGeneratorDriver.Create(new NamedCardFactoryGenerator())
            .RunGeneratorsAndUpdateCompilation(compilation, out _, out var diagnostics);
        return diagnostics;
    }
}
