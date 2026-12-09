using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Majik.Core.Tests.Decisions;

/// <summary>
/// #4611 — the engine does not find an agent through a static. Code that asks
/// a player takes the channel of the player's game
/// (<c>PlayerDecisions.Of</c>). Only the decisions adapter still reads
/// <c>AgentRegistry</c>, for code run with no game, and the card factories
/// until step 8.4 (#4613).
/// </summary>
[Trait("Category", "Guard")]
public sealed class AgentRegistryReadGuardTests
{
    private static readonly Regex Read = new(@"\bAgentRegistry\s*\.\s*(?:Get|Registered)\b", RegexOptions.CultureInvariant);

    [Fact]
    public void NoEngineCode_ReadsTheAgentRegistry()
    {
        var root = RepoRoot();
        var readers = new[] { "Majik.Core", "Majik.Core.Api", "Majik.Bot" }
            .SelectMany(project => Directory.GetFiles(Path.Combine(root, project), "*.cs", SearchOption.AllDirectories))
            .Select(file => (File: file, Path: Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/')))
            .Where(f => !f.Path.Contains("/obj/") && !f.Path.Contains("/bin/"))
            .Where(f => !f.Path.StartsWith("Majik.Core/CardData/Factories/", StringComparison.Ordinal))
            .Where(f => !f.Path.StartsWith("Majik.Core/Decisions/", StringComparison.Ordinal))
            .Where(f => Reads(File.ReadAllText(f.File)))
            .Select(f => f.Path)
            .ToList();

        readers.Should().BeEmpty("ask through PlayerDecisions.Of(player), or ResolutionContext.Decisions");
    }

    [Theory]
    [InlineData("var agent = AgentRegistry.Get(player);", true)]
    [InlineData("var agent = Players.Agents.AgentRegistry\n    .Get(player);", true)]
    [InlineData("Func<Player, IPlayerAgent?> find = AgentRegistry.Get;", true)]
    [InlineData("// AgentRegistry.Get(player) used to be read here", false)]
    [InlineData("AgentRegistry.Set(player, agent);", false)]
    public void TheGuard_SeesAPlantedRead(string code, bool read) => Reads(code).Should().Be(read);

    private static bool Reads(string code) =>
        Read.IsMatch(Regex.Replace(code, @"//[^\n]*|/\*.*?\*/", "", RegexOptions.Singleline));

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found above the test output.");
    }
}
