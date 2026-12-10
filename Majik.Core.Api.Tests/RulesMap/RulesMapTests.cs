using FluentAssertions;
using Xunit;

namespace Majik.Core.Api.Tests.RulesMap;

/// <summary>#5370 — how the map reads a citation, a type, an owners row and a status.</summary>
public sealed class RulesMapTests
{
    private static string[] Cited(string line) => [.. RulesMap.CitedIn(line).Order(StringComparer.Ordinal)];

    [Theory]
    [InlineData("// CR 704.5j: the legend rule", "704.5j")]
    [InlineData("/// Rule 704.5j.", "704.5j")]
    [InlineData("// see rule 614.12a", "614.12a")]
    [InlineData("// SBA 704.5a", "704.5a")]
    [InlineData("public void Rule613_8a_DependencyIsFound()", "613.8a")]
    [InlineData("public void CR704_5j_Legend()", "704.5j")]
    [InlineData("// CR 603.6a/b", "603.6a,603.6b")]
    [InlineData("// CR 704.5a-c", "704.5a,704.5b,704.5c")]
    [InlineData("// CR 603.7c, 603.10a and 400.7", "400.7,603.10a,603.7c")]
    [InlineData("// CR 704.5, 704.6", "704.5,704.6")]
    public void ACitation_IsRead(string line, string expected) => Cited(line).Should().Equal(expected.Split(','));

    [Theory]
    [InlineData("var life = 20.5;")]
    [InlineData("// version 1.2.3 of the card")]
    [InlineData("// CR is short for the rules")]
    [InlineData("// 704.5j without a marker")]
    [InlineData("var x = \"MICR 704.5j\";")]
    public void WhatIsNoCitation_IsNotRead(string line) => Cited(line).Should().BeEmpty();

    [Fact]
    public void ACommentAboveAType_BelongsToThatType_AndNestedTypesToTheirOuterOne()
    {
        string[] lines =
        [
            "namespace X;",
            "/// <summary>CR 704.5a</summary>",
            "public sealed class First",
            "{",
            "    // CR 704.5b",
            "    private sealed class Inner { }",
            "}",
            "",
            "/// <summary>CR 704.5c</summary>",
            "[Something]",
            "public static class Second",
            "{",
            "}",
        ];
        var types = RulesMap.OutermostTypes(lines);
        types.Select(t => t.Name).Should().Equal("First", "Second");
        RulesMap.TypeAt(lines, types, 1, "f").Should().Be("First");
        RulesMap.TypeAt(lines, types, 4, "f").Should().Be("First");
        RulesMap.TypeAt(lines, types, 8, "f").Should().Be("Second");
        RulesMap.TypeAt(["// CR 100.1"], [], 0, "FileName").Should().Be("FileName");
    }

    private static readonly string[] List = ["100.1", "100.1a", "100.1b", "100.2", "704.5", "704.5a", "704.5b", "704.6"];

    [Fact]
    public void AnOwnersRow_NamesARuleItsLetters_ASectionOrARange()
    {
        RulesMap.Named("704.5", List).Rules.Should().Equal("704.5", "704.5a", "704.5b");
        RulesMap.Named("100.1", List).Rules.Should().Equal("100.1", "100.1a", "100.1b");
        RulesMap.Named("100.1a", List).Rules.Should().Equal("100.1a");
        RulesMap.Named("100", List).Rules.Should().Equal("100.1", "100.1a", "100.1b", "100.2");
        RulesMap.Named("100.1a-100.2", List).Rules.Should().Equal("100.1a", "100.1b", "100.2");
        RulesMap.Named("704.5c", List).Problem.Should().Contain("not a rule");
        RulesMap.Named("705", List).Problem.Should().Contain("not a section");
        RulesMap.Named("100.2-100.1", List).Problem.Should().Contain("backwards");
    }

    [Fact]
    public void AnOwnersRow_ThatNamesNoRule_IsAProblem()
    {
        RulesMap.OwnerProblems([new("704.5a", "#1", ""), new("999.9", "#2", ""), new("100.1", "soon", "")], List)
            .Should().HaveCount(2).And.Contain(p => p.Contains("999.9")).And.Contain(p => p.Contains("soon"));
    }

    [Fact]
    public void TheStatus_GoesByWhoCites_AndAnOwnerIsNamedOnlyForAGap()
    {
        var inventory = new RulesMap.Inventory();
        inventory.EngineTypes["100.1"] = new() { ["Game"] = 1 };
        inventory.GameTests.Add("100.1");
        inventory.EngineTypes["100.1a"] = new() { ["Game"] = 2 };
        inventory.GameTests.Add("100.1b");
        inventory.Cards.Add("100.2");
        inventory.EngineTypes["704.5"] = new() { ["A"] = 1, ["B"] = 5, ["C"] = 1, ["D"] = 3 };
        var rows = RulesMap.Build(List, [new("100", "#7", ""), new("704.5", "#8", "")], inventory).ToDictionary(r => r.Rule);
        rows["100.1"].Should().Be(new RulesMap.Row("100.1", RulesMap.Proved, "Game", ""));
        rows["100.1a"].Status.Should().Be(RulesMap.Implemented);
        rows["100.1a"].Owner.Should().Be("#7");
        rows["100.1b"].Status.Should().Be(RulesMap.TestedOnly);
        rows["100.2"].Status.Should().Be(RulesMap.CitedElsewhere);
        rows["704.5"].Mechanism.Should().Be("B; D; A; ...");
        rows["704.5a"].Status.Should().Be(RulesMap.NotStarted);
        rows["704.5a"].Owner.Should().Be("#8");
    }

    [Fact]
    public void ATestPlaysAGame_WhenItHoldsTestsAndUsesTheHarnessOrIsInTheFacadeProject()
    {
        RulesMap.PlaysAGame("Majik.Core.Tests/X.cs", "[Fact] void A() { new TestGame(); }").Should().BeTrue();
        RulesMap.PlaysAGame("Majik.Core.Tests/X.cs", "[Fact] void A() { }").Should().BeFalse();
        RulesMap.PlaysAGame("Majik.Core.Api.Tests/X.cs", "[Theory] void A() { }").Should().BeTrue();
        RulesMap.PlaysAGame("Majik.Core.Api.Tests/X.cs", "static class Helper { }").Should().BeFalse();
    }

    [Fact]
    public void AFile_IsClassifiedByItsPlace()
    {
        RulesMap.KindOf("Majik.Core/Combat/CombatState.cs").Should().Be(RulesMap.Kind.Engine);
        RulesMap.KindOf("Majik.Core.Api/GameFacade.cs").Should().Be(RulesMap.Kind.Engine);
        RulesMap.KindOf("Majik.Core/CardData/Factories/LightningBoltFactory.cs").Should().Be(RulesMap.Kind.Card);
        RulesMap.KindOf("Majik.Core/CardData/OracleSpellBinder.cs").Should().Be(RulesMap.Kind.Engine);
        RulesMap.KindOf("Majik.Bot/Search.cs").Should().Be(RulesMap.Kind.Bot);
        RulesMap.KindOf("Majik.Core.Tests/Rules/X.cs").Should().Be(RulesMap.Kind.Test);
        RulesMap.KindOf("Majik.Core.Api.Tests/RulesMap/RulesMapTests.cs").Should().Be(RulesMap.Kind.None);
    }
}
