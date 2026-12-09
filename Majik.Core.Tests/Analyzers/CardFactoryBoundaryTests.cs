using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Analyzers;
using Xunit;

namespace Majik.Core.Tests.Analyzers;

/// <summary>
/// #4619 (structural step 8.10) — the engine names no card factory. MJKB10
/// (<see cref="CardFactoryReferenceAnalyzer"/>) fails the build of
/// <c>Majik.Core</c> and <c>Majik.Core.Api</c> on a reference to the factories'
/// namespace; these tests hold what the rule stands on, and the projects it
/// does not run in. The count is zero and there is no baseline.
/// </summary>
[Trait("Category", "Guard")]
public sealed class CardFactoryBoundaryTests
{
    private static readonly string Namespace = CardFactoryReferenceAnalyzer.Namespace;

    private static readonly Regex Declares = new(
        @"^\s*namespace\s+" + Regex.Escape(CardFactoryReferenceAnalyzer.Namespace) + @"(\.[\w.]+)?\s*[;{]?\s*$",
        RegexOptions.Multiline);

    /// <summary>The rule is by namespace, so the namespace is the folder: a file
    /// under <c>CardData/Factories</c> declares it, and no other file does. A
    /// factory cannot leave the rule by moving, nor engine code join the cards
    /// by declaring their namespace.</summary>
    [Fact]
    public void TheFactoriesNamespace_IsTheFactoriesFolder()
    {
        var core = Path.Combine(RepoRoot(), "Majik.Core");
        var folder = Path.Combine(core, "CardData", "Factories") + Path.DirectorySeparatorChar;

        var misplaced = Sources(core)
            .Where(f => f.StartsWith(folder, StringComparison.OrdinalIgnoreCase) != Declares.IsMatch(File.ReadAllText(f)))
            .Select(f => Path.GetRelativePath(core, f).Replace('\\', '/'))
            .ToList();

        misplaced.Should().BeEmpty(
            $"a file declares {Namespace} exactly when it is under Majik.Core/CardData/Factories");
    }

    /// <summary>MJKB10 finds the namespace by name and reports nothing when it
    /// is missing, so a rename would lift the rule silently.</summary>
    [Fact]
    public void TheFactoriesNamespace_Exists()
    {
        typeof(Majik.Core.Cards.Card).Assembly.GetTypes()
            .Count(t => t.Namespace == Namespace)
            .Should().BeGreaterThan(1000, "the card factories are in the namespace MJKB10 guards");
    }

    /// <summary>What card code and engine code both use is the engine's: the
    /// name registry, the attribute a factory carries, and the helpers the
    /// binders share with factories are outside the factories' namespace.</summary>
    [Theory]
    [InlineData(typeof(Majik.Core.CardData.CardNameAttribute))]
    [InlineData(typeof(Majik.Core.CardData.ImplementedCardNames))]
    [InlineData(typeof(Majik.Core.CardData.NamedCardFactory))]
    [InlineData(typeof(Majik.Core.CardData.NamedSpellDefinitions))]
    [InlineData(typeof(Majik.Core.CardData.ContextOpponents))]
    [InlineData(typeof(Majik.Core.CardData.AuraSpellDefinitionBuilder))]
    [InlineData(typeof(Majik.Core.Effects.TypeEffects))]
    public void WhatTheEngineUses_IsNotAFactoryType(Type shared) =>
        shared.Namespace.Should().NotStartWith(Namespace);

    /// <summary>The bot and the server compose games through the API; neither
    /// names a factory. MJKB10 does not run there (they are not engine
    /// projects), so their source is read. <c>Majik.Console</c> is a tool that
    /// builds cards directly and is not held to this.</summary>
    [Theory]
    [InlineData("Majik.Bot")]
    [InlineData("Majik.Bot.Probes")]
    [InlineData("Majik.Server")]
    public void ProjectsAroundTheEngine_NameNoFactory(string project)
    {
        var root = Path.Combine(RepoRoot(), project);
        var comment = new Regex(@"//.*$", RegexOptions.Multiline);

        var offenders = Sources(root)
            .Where(f => comment.Replace(File.ReadAllText(f), "").Contains(Namespace, StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .ToList();

        offenders.Should().BeEmpty($"{project} reaches a card by name, through NamedCardFactory or the API");
    }

    /// <summary>The rule runs where the engine list is: both engine projects
    /// import the props file that supplies it.</summary>
    [Theory]
    [InlineData("Majik.Core")]
    [InlineData("Majik.Core.Api")]
    public void EngineProjects_RunTheRule(string project)
    {
        var root = RepoRoot();
        File.ReadAllText(Path.Combine(root, project, project + ".csproj"))
            .Should().Contain(@"Majik.Core.Analyzers\BannedApi.props");
        File.ReadAllText(Path.Combine(root, "Majik.Core.Analyzers", "BannedApi.props"))
            .Should().Contain(GuardLists.Engine);
    }

    private static IEnumerable<string> Sources(string directory) =>
        Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found");
    }
}
