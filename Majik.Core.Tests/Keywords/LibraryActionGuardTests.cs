using System.Text.RegularExpressions;
using FluentAssertions;
using Majik.Core.Tests.Services;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Majik.Core.Tests.Keywords;

[Trait("Category", "Guard")]
public sealed class LibraryActionGuardTests
{
    // These adapters translate a decision that the engine has already made into an agent or client question.
    private static readonly HashSet<string> Adapters =
    [
        "Majik.Core/Decisions/ChannelAgent.cs", "Majik.Core/Decisions/AgentDecider.cs",
        "Majik.Core.Api/RemoteAgent.cs", "Majik.Core.Api/BotReplay/RecordingPlayerAgent.cs",
        "Majik.Core.Api/BotReplay/ScriptedPlayerAgent.cs",
    ];

    private static bool Bypasses(string source)
    {
        if (!Regex.IsMatch(source, "Scry|Surveil|scry|surveil")) return false;
        var nodes = CSharpSyntaxTree.ParseText(source).GetRoot().DescendantNodes();
        foreach (var node in nodes)
        {
            if (node is InvocationExpressionSyntax call && call.Expression is MemberAccessExpressionSyntax method)
            {
                var receiver = method.Expression.ToString().Split('.').Last();
                var name = method.Name.Identifier.ValueText;
                if (name is "ChooseScryDecisionAsync" or "ChooseSurveilDecisionAsync" or "ScryAsync" or "SurveilAsync"
                    || receiver == "Fx" && name is "Scry" or "Surveil"
                    || receiver is "ScryAction" or "SurveilAction" && name is "Apply" or "NothingToSee")
                    return true;
            }
            if (node is MemberAccessExpressionSyntax { Expression: var reason, Name.Identifier.ValueText: "Scry" or "Surveil" }
                && reason.ToString().EndsWith("DecisionReason", StringComparison.Ordinal)) return true;
            if (node is ObjectCreationExpressionSyntax creation)
            {
                var type = creation.Type.ToString().Split('.').Last();
                if (type == "SurveilEvent" || type == "KeywordActionEvent" &&
                    Regex.IsMatch(creation.ArgumentList?.Arguments.FirstOrDefault()?.ToString() ?? "", "scry|surveil", RegexOptions.IgnoreCase))
                    return true;
            }
        }
        return false;
    }

    [Fact]
    public void CardCodeCannotAskOrAnnounceTheKeywordOutsideItsAction()
    {
        var root = ApnapOrderGuardTests.RepoRoot();
        var files = new[] { "Majik.Core", "Majik.Core.Api" }.SelectMany(project =>
            Directory.EnumerateFiles(Path.Combine(root, project), "*.cs", SearchOption.AllDirectories));
        var failures = new List<string>();
        foreach (var path in files)
        {
            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (relative.Contains("/obj/") || relative.Contains("/bin/") || Adapters.Contains(relative)
                || relative == "Majik.Core/Keywords/LibraryKeywordAction.cs") continue;
            if (Bypasses(File.ReadAllText(path))) failures.Add(relative);
        }
        failures.Should().BeEmpty("every scry and surveil must settle its intent before the look");
    }

    [Theory]
    [InlineData("Fx.Scry(p, 1, partition);")]
    [InlineData("Fx.Surveil(p, 3, partition, bus);")]
    [InlineData("ScryAction.Apply(p, 1, partition);")]
    [InlineData("await agent.ChooseSurveilDecisionAsync(view, cards);")]
    [InlineData("await decisions.Ask(new Separate(p, new DecisionContext(DecisionReason.Scry), cards));")]
    [InlineData("bus.Publish(new KeywordActionEvent(KeywordActionFamilies.Scry, p, n, cards));")]
    public void RecognizesBypasses(string body) =>
        Bypasses($"class Card {{ async Task Resolve() {{ {body} }} }}").Should().BeTrue();
}
