using FluentAssertions;
using Majik.Core.Analyzers;
using Xunit;

namespace Majik.Core.Tests.Analyzers;

/// <summary>
/// L5 (#4623, R14) — MJKB11: a switch over a closed definition hierarchy is the per-kind
/// interpreter the design replaces. Stand-in records on a small compilation.
/// </summary>
public sealed partial class BannedApiAnalyzerTests
{
    private const string DefinitionKinds = """
        namespace Majik.Core.Definitions
        {
            public abstract record EffectDef;
            public sealed record Pump(int N) : EffectDef;
            public abstract record FrameDef;
            public sealed record Act : FrameDef;
            public abstract record CostDef;
            public abstract record QuantityDef;
            public abstract record LinkDef;
            public abstract record Affected;
        }
        namespace Majik.Core.Layers
        {
            public abstract record AbilityDef;
            public sealed record Kw : AbilityDef;
        }
        """;

    [Theory]
    [InlineData("int M(EffectDef e) { switch (e) { case Pump: return 1; default: return 0; } }", 1)]
    [InlineData("int M(EffectDef e) => e switch { Pump p => p.N, _ => 0 };", 1)]
    [InlineData("int M(Pump e) => e switch { { N: 1 } => 1, _ => 0 };", 1)]
    [InlineData("int M(FrameDef e) => e switch { Act => 1, _ => 0 };", 1)]
    [InlineData("int M(CostDef e) => e switch { _ => 0 };", 1)]
    [InlineData("int M(QuantityDef e) => e switch { _ => 0 };", 1)]
    [InlineData("int M(LinkDef e) => e switch { _ => 0 };", 1)]
    [InlineData("int M(Affected e) => e switch { _ => 0 };", 1)]
    // The layer engine's own view, a member read, and a switch over something else are allowed.
    [InlineData("int M(Majik.Core.Layers.AbilityDef e) => e switch { Majik.Core.Layers.Kw => 1, _ => 0 };", 0)]
    [InlineData("int M(Pump e) => e.N switch { 1 => 1, _ => 0 };", 0)]
    [InlineData("int M(string s) { switch (s) { case \"a\": return 1; default: return 0; } }", 0)]
    [InlineData("bool M(EffectDef e) => e is Pump;", 0)]
    public async Task SwitchOverDefinitionKind(string member, int expected)
    {
        var diagnostics = await Run(
            "using Majik.Core.Definitions;\n" + DefinitionKinds + "\nclass Zz { " + member + " }");

        diagnostics.Where(d => d.Id == "MJKB11").Should().HaveCount(expected);
    }

    [Fact]
    public async Task SwitchOverDefinitionKind_RunsInTheBotsList_AndNotWithoutAList()
    {
        const string Source = "using Majik.Core.Definitions;\n" + DefinitionKinds + "\nclass Zz { int M(EffectDef e) => e switch { _ => 0 }; }";

        (await Run(Source, list: GuardLists.PlayerPick)).Where(d => d.Id == "MJKB11").Should().HaveCount(1);
        (await Run(Source, list: null)).Where(d => d.Id == "MJKB11").Should().BeEmpty();
    }
}
