using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;
using Xunit.Abstractions;

namespace Majik.Core.Tests.TargetingGuards;

/// <summary>
/// #3982 — the inventory of the places that raise a target prompt (a
/// <c>ChooseTargets</c> decision, or <c>IPlayerAgent.ChooseTargetsAsync</c>). Every target prompt offers only
/// what its spell or ability can target (CR 115.4): the shared collector
/// (<c>TargetCollection.CollectAsync</c>) filters every pool through
/// <c>TargetCollection.TargetableOnly</c>, and a prompt raised anywhere else
/// must filter its pool through that same check (or through
/// <c>Spell.IsLegalNewTarget</c> or <c>TargetEvaluator.Candidates</c>, #4601,
/// which apply it).
/// </summary>
[Trait("Category", "Guard")]
public class TargetPromptSitesGuardTests(ITestOutputHelper output)
{
    private static readonly Regex Prompt = new(@"\.ChooseTargetsAsync\(\s*(ctx|rc\.Game|ctx\.Game|game|ctx2)\b|new [\w.]*ChooseTargets\((?!\))");

    /// <summary>Files that raise the prompt without filtering, with the
    /// reason. Shrink-only.</summary>
    private static readonly Dictionary<string, string> Exempt = new(StringComparer.Ordinal)
    {
        // The shared collector itself.
        ["Majik.Core/Targeting/TargetCollection.cs"] = "the shared collector",
        // Build the decision over a request the engine already built.
        ["Majik.Core/Decisions/ChannelAgent.cs"] = "agent front",
        ["Majik.Core.Api/RemoteAgent.cs"] = "judges the prompt it is given",
        // Agent decorators pass a prompt the engine built through unchanged.
        ["Majik.Core.Api/BotReplay/RecordingPlayerAgent.cs"] = "decorator",
        ["Majik.Core.Api/BotReplay/ScriptedPlayerAgent.cs"] = "decorator",
        // Helpers over a caller's pre-filtered pool; nothing calls them today.
        ["Majik.Core/Players/Agents/PlayerAgentTargetingExtensions.cs"] = "caller filters",
    };

    private static string Root([CallerFilePath] string path = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "..", ".."));

    [Fact]
    public void EveryTargetPrompt_FiltersItsPoolThroughTheSharedTargetabilityCheck()
    {
        var root = Root();
        var sites = new List<string>();
        var unfiltered = new List<string>();
        foreach (var project in new[] { "Majik.Core", "Majik.Core.Api" })
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, project), "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")) continue;
            var text = File.ReadAllText(file);
            if (!Prompt.IsMatch(text)) continue;
            var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            sites.Add(rel);
            if (Exempt.ContainsKey(rel)) continue;
            // #4601 — TargetEvaluator.Candidates applies the same check (it is
            // the one evaluation of a target requirement).
            if (!text.Contains("TargetCollection.TargetableOnly(") && !text.Contains("IsLegalNewTarget(")
                && !text.Contains("TargetEvaluator.Candidates(")) unfiltered.Add(rel);
        }

        output.WriteLine($"CLASS target prompt sites {sites.Count}: {string.Join(", ", sites)}");
        sites.Count.Should().BeGreaterThan(3, "the scan must reach the class");
        unfiltered.Should().BeEmpty("a target prompt offers only what its spell or ability can target (CR 115.4)");
        Exempt.Keys.Except(sites).Should().BeEmpty("an exemption for a file that no longer prompts leaves the list");
    }
}
