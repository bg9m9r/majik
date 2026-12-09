using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace Majik.Core.Tests.Decisions;

/// <summary>
/// #5179 — which prompt method answers a decision follows from its record
/// (<c>AgentDecider.RouteOf</c>). Only <c>ChannelAgent</c> names one
/// (<c>Decision.Via</c>), to hand a prompt method's call back to that method.
/// Code that asks a question says what it is with a reason and an intent.
/// </summary>
public sealed class PromptMethodOverrideGuardTests
{
    private static readonly Regex Override = new(@"\bVia\s*=(?![=>])", RegexOptions.CultureInvariant);

    [Fact]
    public void OnlyTheChannelAgent_NamesThePromptMethodOfADecision()
    {
        var root = RepoRoot();
        var setters = new[] { "Majik.Core", "Majik.Core.Api", "Majik.Bot", "Majik.Console", "Majik.Server" }
            .SelectMany(project => Directory.GetFiles(Path.Combine(root, project), "*.cs", SearchOption.AllDirectories))
            .Select(file => (File: file, Path: Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/')))
            .Where(f => !f.Path.Contains("/obj/") && !f.Path.Contains("/bin/"))
            .Where(f => Sets(File.ReadAllText(f.File)))
            .Select(f => f.Path)
            .ToList();

        setters.Should().Equal(["Majik.Core/Decisions/ChannelAgent.cs"],
            "ask with a DecisionReason and a BotIntent, and let RouteOf find the method");
    }

    [Theory]
    [InlineData("new YesNo(p, cx) { Via = PromptMethod.ChooseYesNoNamed };", true)]
    [InlineData("var d = decision with\n{\n    Via\n        = method,\n};", true)]
    [InlineData("var asked = d.Via is not null;", false)]
    [InlineData("if (d.Via == PromptMethod.Choose) { }", false)]
    [InlineData("// Via = PromptMethod.Choose is the channel agent's", false)]
    public void TheGuard_SeesAPlantedOverride(string code, bool set) => Sets(code).Should().Be(set);

    private static bool Sets(string code) =>
        Override.IsMatch(Regex.Replace(code, @"//[^\n]*|/\*.*?\*/", "", RegexOptions.Singleline));

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Majik.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Majik.sln not found above the test output.");
    }
}
