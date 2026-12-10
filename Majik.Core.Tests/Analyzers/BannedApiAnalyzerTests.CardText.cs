using FluentAssertions;
using Majik.Core.Analyzers;
using Xunit;

namespace Majik.Core.Tests.Analyzers;

/// <summary>
/// L7 (#5377, line-shape proof design 6.1) — MJKB12: no code of the game path refers to <c>Majik.Core.CardText</c>, the
/// one reader of printed text. Stand-in types on a small compilation.
/// </summary>
public sealed partial class BannedApiAnalyzerTests
{
    private const string Reader = """
        namespace Majik.Core.CardText
        {
            public static class LineSplitter { public static int Count() => 1; }
            public sealed record PrintedLine(int Number) { public int Parts => 1; }
            public static class Text { public static int Words(this string s) => 1; }
            namespace Families { public static class Flying { public static int Read() => 1; } }
        }
        namespace Majik.Core.CardData { public static class Api { public static Majik.Core.CardText.PrintedLine First() => new(1); } }
        """;

    private static string CardTextSource(string consumer) => Reader + "\n" + consumer;

    [Theory]
    // Every namespace of the game path, a name used, a type named, a using.
    [InlineData("Game", "int M() => Majik.Core.CardText.LineSplitter.Count();", 1)]
    [InlineData("Rules", "int M() => Majik.Core.CardText.LineSplitter.Count();", 1)]
    [InlineData("Stack", "int M() => Majik.Core.CardText.LineSplitter.Count();", 1)]
    [InlineData("Zones", "int M() => Majik.Core.CardText.LineSplitter.Count();", 1)]
    [InlineData("Effects", "int M() => Majik.Core.CardText.LineSplitter.Count();", 1)]
    [InlineData("Combat", "int M() => Majik.Core.CardText.LineSplitter.Count();", 1)]
    [InlineData("Layers", "int M() => Majik.Core.CardText.LineSplitter.Count();", 1)]
    [InlineData("Targeting", "int M() => Majik.Core.CardText.LineSplitter.Count();", 1)]
    [InlineData("Payments", "int M() => Majik.Core.CardText.LineSplitter.Count();", 1)]
    [InlineData("StateMachine", "int M() => Majik.Core.CardText.LineSplitter.Count();", 1)]
    [InlineData("Game.Phases", "int M() => Majik.Core.CardText.LineSplitter.Count();", 1)]
    [InlineData("Rules", "Majik.Core.CardText.PrintedLine? line;", 1)]
    // Not the game path: the card data, the API, the reader itself, a namespace that only starts like one.
    [InlineData("CardData", "int M() => Majik.Core.CardText.LineSplitter.Count();", 0)]
    [InlineData("Api", "int M() => Majik.Core.CardText.LineSplitter.Count();", 0)]
    [InlineData("Gameplay", "int M() => Majik.Core.CardText.LineSplitter.Count();", 0)]
    [InlineData("Rules", "int M() => 1;", 0)]
    public async Task GamePathCode_ThatNamesTheReader_IsReported(string space, string member, int expected)
    {
        var diagnostics = await Run(CardTextSource($"namespace Majik.Core.{space} {{ class Zz {{ {member} }} }}"));

        diagnostics.Where(d => d.Id == "MJKB12").Should().HaveCount(expected);
    }

    [Fact]
    public async Task GamePathCode_ThatUsesTheReadersNamespace_IsReported()
    {
        var diagnostics = await Run(CardTextSource("namespace Majik.Core.Stack { using Majik.Core.CardText; class Zz { int M() => LineSplitter.Count(); } }"));

        diagnostics.Where(d => d.Id == "MJKB12").Should().HaveCount(2, "the using and the name it brings in");
    }

    [Fact]
    public async Task TheReaderItself_AndTheRestOfTheEngine_MayUseIt()
    {
        var diagnostics = await Run(CardTextSource("""
            namespace Majik.Core.CardText { class Inside { int M() => LineSplitter.Count(); } }
            namespace Majik.Core.CardData { using Majik.Core.CardText; class Outside { int M() => LineSplitter.Count(); } }
            """));

        diagnostics.Where(d => d.Id == "MJKB12").Should().BeEmpty();
    }

    [Fact]
    public async Task TheRule_RunsInTheEngineList_AndNotWithoutAList()
    {
        var source = CardTextSource("namespace Majik.Core.Rules { class Zz { int M() => Majik.Core.CardText.LineSplitter.Count(); } }");

        (await Run(source)).Where(d => d.Id == "MJKB12").Should().HaveCount(1);
        (await Run(source, list: null)).Where(d => d.Id == "MJKB12").Should().BeEmpty();
    }

    [Theory]
    // The holes a name check alone leaves: a using static, an alias of a type or of the namespace, a member reached through a
    // value another namespace returned, an extension method, a type of a namespace under the reader's, a nested namespace
    // declaration.
    [InlineData("namespace Majik.Core.Rules { using static Majik.Core.CardText.LineSplitter; class Zz { int M() => Count(); } }", 2)]
    [InlineData("namespace Majik.Core.Rules { using L = Majik.Core.CardText.LineSplitter; class Zz { int M() => L.Count(); } }", 1)]
    [InlineData("namespace Majik.Core.Rules { using T = Majik.Core.CardText; class Zz { int M() => T.LineSplitter.Count(); } }", 2)]
    [InlineData("namespace Majik.Core.Rules { class Zz { int M() => Majik.Core.CardData.Api.First().Parts; } }", 1)]
    [InlineData("namespace Majik.Core.Rules { using Majik.Core.CardText; class Zz { int M() => \"a\".Words(); } }", 2)]
    [InlineData("namespace Majik.Core.Rules { class Zz { int M() => Majik.Core.CardText.Families.Flying.Read(); } }", 1)]
    [InlineData("namespace Majik.Core { namespace Rules { class Zz { int M() => Majik.Core.CardText.LineSplitter.Count(); } } }", 1)]
    public async Task GamePathCode_ThatReachesTheReader_WithoutNamingItsType_IsReported(string consumer, int expected)
    {
        var diagnostics = await Run(CardTextSource(consumer));

        diagnostics.Where(d => d.Id == "MJKB12").Should().HaveCount(expected);
    }
}
